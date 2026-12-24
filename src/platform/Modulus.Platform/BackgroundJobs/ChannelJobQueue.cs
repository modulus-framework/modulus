namespace Modulus.BackgroundJobs;

using System.Threading.Channels;
using Cronos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modulus.Core.Abstractions;
using Modulus.Core.Correlation;
using Modulus.Observability;

// Ambient context captured at enqueue and restored on the worker, so tenant
// query filters and log correlation behave inside the job as they did on the
// enqueuing flow (mirrors EnvelopeAmbientScope for broker messages).
internal sealed record JobEnvelope(
    Type JobType,
    Type ArgsType,
    object Args,
    TimeSpan Delay = default,
    Guid? TenantId = null,
    string? CorrelationId = null,
    Guid? InitiatorId = null,
    string? Actor = null,
    string? AgentId = null,
    int Attempt = 1);

internal sealed record RecurringEntry(
    JobEnvelope Envelope,
    CronExpression Cron,
    DateTime NextRun);

/// <summary>
/// In-memory background job queue backed by <see cref="Channel{T}"/>.
/// Enqueued jobs run on a worker pool, and recurring jobs fire on a 30-second
/// scheduler — but all state (enqueued jobs, delayed jobs, cron schedules) is
/// held in memory and lost on process shutdown.
/// <para>
/// <b>Development use only.</b> For production, register a durable scheduler
/// (Quartz.NET, Hangfire) that persists jobs to a database and coordinates
/// execution across replicas. See <see cref="IJobScheduler"/> for the durability
/// boundary and why multi-replica deployments should not use this.
/// </para>
/// </summary>
public sealed class ChannelJobQueue(
    IServiceProvider sp,
    ILogger<ChannelJobQueue> logger,
    TimeSpan? recurringTick = null)
    : IJobScheduler, IHostedService
{
    // How often the recurring scheduler checks for due jobs. Thirty seconds in production; tests pass a shorter tick.
    private readonly TimeSpan _recurringTick = recurringTick ?? TimeSpan.FromSeconds(30);

    private readonly Channel<JobEnvelope> _channel =
        Channel.CreateBounded<JobEnvelope>(
            new BoundedChannelOptions(10_000)
            {
                SingleReader = false,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait,
            });

    private readonly Dictionary<string, RecurringEntry> _recurring = [];
    private readonly Lock _recurringLock = new();

    // Job workers and the recurring scheduler are cancelled on different
    // schedules during shutdown (see StopAsync): the scheduler stops
    // immediately since it has no in-flight work worth draining, while
    // workers keep reading the channel until it drains or the grace period
    // elapses, whichever comes first.
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _recurringCts;

    // Tracked so StopAsync can await in-flight workers for graceful shutdown.
    private Task? _recurringTask;
    private readonly List<Task> _workers = [];

    // ── IJobScheduler ─────────────────────────────────────────────
    public async Task EnqueueAsync<TJob, TArgs>(
        TArgs args, CancellationToken ct)
        where TJob : IBackgroundJob<TArgs>
    {
        var initiatorId = ResolveInitiatorId();
        var envelope = new JobEnvelope(
            typeof(TJob), typeof(TArgs), args!,
            TenantId: ResolveTenantId(),
            CorrelationId: ResolveCorrelationId(),
            InitiatorId: initiatorId,
            Actor: ResolveActor(typeof(TJob), initiatorId),
            AgentId: ResolveAgentId());
        await _channel.Writer.WriteAsync(envelope, ct);
        ModulusMeters.JobsQueueDepth.Add(1);
    }

    public Task ScheduleAsync<TJob, TArgs>(
        TArgs args, TimeSpan delay, CancellationToken ct)
        where TJob : IBackgroundJob<TArgs>
    {
        var initiatorId = ResolveInitiatorId();
        var envelope = new JobEnvelope(
            typeof(TJob), typeof(TArgs), args!,
            TenantId: ResolveTenantId(),
            CorrelationId: ResolveCorrelationId(),
            InitiatorId: initiatorId,
            Actor: ResolveActor(typeof(TJob), initiatorId),
            AgentId: ResolveAgentId());

        // Fire-and-forget: cancellation is expected (shutdown / caller abort)
        // and must not surface as an unobserved task exception; any other
        // fault is logged so a lost delayed enqueue is diagnosable.
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, ct);
                await _channel.Writer.WriteAsync(envelope, ct);
                ModulusMeters.JobsQueueDepth.Add(1);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to enqueue delayed job {JobType} after {Delay}",
                    typeof(TJob).Name, delay);
            }
        }, ct);
        return Task.CompletedTask;
    }

    public void AddRecurring<TJob, TArgs>(
        string jobId, string cronExpression, TArgs args, DateTime? firstRunAt = null)
        where TJob : IBackgroundJob<TArgs>
    {
        // A recurring job runs as the system, named by its id, and carries no person.
        var envelope = new JobEnvelope(
            typeof(TJob), typeof(TArgs), args!,
            TenantId: ResolveTenantId(),
            CorrelationId: ResolveCorrelationId(),
            Actor: JobActor.ForSystem(jobId));
        var cron = CronExpression.Parse(cronExpression);
        var nextRun = cron.GetNextOccurrence(
            DateTimeOffset.UtcNow, TimeZoneInfo.Utc);

        lock (_recurringLock)
        {
            // firstRunAt lets a caller (tests, a catch-up after a restart) make the first run due before the next cron time.
            _recurring[jobId] = new RecurringEntry(
                envelope, cron, firstRunAt ?? nextRun?.UtcDateTime ?? DateTime.UtcNow);
        }

        ModulusMeters.RecurringJobCount.Add(1);
        logger.LogInformation(
            "Recurring job {JobId} scheduled with '{Cron}', next run at {NextRun:O}",
            jobId, cronExpression, nextRun);
    }

    public void RemoveRecurring(string jobId)
    {
        lock (_recurringLock)
        {
            if (_recurring.Remove(jobId))
                ModulusMeters.RecurringJobCount.Add(-1);
        }
    }

    // ── IHostedService ────────────────────────────────────────────
    public Task StartAsync(CancellationToken ct)
    {
        var env = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
        if (!string.Equals(env, "Development", StringComparison.OrdinalIgnoreCase))
            logger.LogWarning(
                "ChannelJobQueue is in-memory (bounded 10,000, lost on shutdown, duplicated across replicas). " +
                "Register a durable scheduler (Quartz/Hangfire) for Production.");

        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _recurringCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // Recurring-job scheduler — checks every 30 seconds
        _recurringTask = Task.Run(() => RecurringSchedulerAsync(_recurringCts.Token), _recurringCts.Token);

        // Worker pool
        var workerCount = Math.Max(1, Environment.ProcessorCount / 2);
        for (var i = 0; i < workerCount; i++)
            _workers.Add(Task.Run(() => ProcessLoopAsync(_cts.Token), _cts.Token));

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        // Stop scheduling new recurring triggers right away — shutdown should
        // not fire a fresh cron tick while workers are still draining the
        // channel below. Unlike a running job, an unscheduled tick has no
        // in-flight state worth waiting on.
        if (_recurringCts is not null)
            await _recurringCts.CancelAsync();

        // Complete BEFORE cancelling: this stops new writes and lets each
        // worker's ReadAllAsync finish naturally once the channel drains,
        // instead of throwing immediately out from under already-queued
        // jobs. This is what actually gives the grace period below
        // something to wait for — previously _cts was cancelled first, so
        // ReadAllAsync(ct) threw on the very next iteration and every
        // still-queued job was dropped unprocessed.
        _channel.Writer.Complete();

        var pending = _workers.ToList();
        if (_recurringTask is not null)
            pending.Add(_recurringTask);

        // Give in-flight workers a bounded grace period to drain instead of
        // returning immediately and orphaning running jobs.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await Task.WhenAll(pending).WaitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "Background job workers did not stop within the shutdown timeout.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "One or more background job workers faulted during shutdown.");
        }
        finally
        {
            // Cancel LAST: unblocks anything still stuck (a hung job that
            // observes its CancellationToken) once the drain window is over,
            // so this method always returns instead of leaking those tasks
            // running past it.
            if (_cts is not null)
                await _cts.CancelAsync();
            _cts?.Dispose();
            _recurringCts?.Dispose();
        }
    }

    // ── Recurring scheduler ───────────────────────────────────────
    private async Task RecurringSchedulerAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_recurringTick);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await timer.WaitForNextTickAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var now = DateTime.UtcNow;
            var toEnqueue = new List<(string JobId, JobEnvelope Envelope, DateTime NextRun)>();

            lock (_recurringLock)
            {
                foreach (var (jobId, entry) in _recurring)
                {
                    if (entry.NextRun > now)
                        continue;

                    var next = entry.Cron.GetNextOccurrence(
                        DateTimeOffset.UtcNow, TimeZoneInfo.Utc);

                    toEnqueue.Add((jobId, entry.Envelope,
                        next?.UtcDateTime ?? now.AddHours(1)));
                }

                // Update next-run times
                foreach (var (jobId, _, nextRun) in toEnqueue)
                    _recurring[jobId] = _recurring[jobId] with { NextRun = nextRun };
            }

            foreach (var (jobId, envelope, _) in toEnqueue)
            {
                try
                {
                    await _channel.Writer.WriteAsync(envelope, ct);
                    ModulusMeters.JobsQueueDepth.Add(1);
                    logger.LogInformation("Recurring job {JobId} enqueued", jobId);
                }
                catch (OperationCanceledException)
                {
                    // Shutdown raced this write (see StopAsync) — expected,
                    // not a failure worth logging as an error.
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failed to enqueue recurring job {JobId}", jobId);
                }
            }
        }
    }

    // ── Worker ────────────────────────────────────────────────────
    private async Task ProcessLoopAsync(CancellationToken ct)
    {
        await foreach (var envelope in _channel.Reader.ReadAllAsync(ct))
        {
            await using var scope = sp.CreateAsyncScope();
            ModulusMeters.JobsStarted.Add(1);
            ModulusMeters.JobsQueueDepth.Add(-1);

            // The actor the job runs as (A6-2): visible to the job through JobContext and to every log line of this job.
            if (scope.ServiceProvider.GetService<JobContext>() is { } jobContext)
            {
                jobContext.Actor = envelope.Actor;
                jobContext.AgentId = envelope.AgentId;
            }
            using var actorScope = logger.BeginScope(new Dictionary<string, object?> { ["JobActor"] = envelope.Actor });

            // Restore the ambient tenant/correlation captured at enqueue.
            // The accessors are stateless AsyncLocal wrappers, so resolving
            // them here (outside the job's scope) sets the flow the job then
            // runs on. The tenant id is verified (ITenantContextRestorer): a job
            // queued for a tenant that has since been deactivated or deleted does
            // not run in its scope.
            IDisposable? tenantScope;
            try
            {
                tenantScope = envelope.TenantId is { } tenantId
                    ? sp.EnterTenant(await sp.VerifyTenantAsync(tenantId, ct))
                    : null;
            }
            catch (TenantContextRejectedException ex)
            {
                ModulusMeters.JobsFailed.Add(1);
                logger.LogError(ex, "Job {Type} dropped: its tenant context was rejected.", envelope.JobType.Name);
                continue;
            }

            using var _ = tenantScope;
            using var correlationScope = envelope.CorrelationId is { } correlationId
                && sp.GetService<ICorrelationContext>() is { } correlation
                    ? correlation.BeginScope(correlationId)
                    : null;

            if (envelope.InitiatorId is { } initiatorId
                && scope.ServiceProvider.GetService<IJobInitiatorGuard>() is { } guard
                && !await guard.MayRunAsync(initiatorId, ct))
            {
                logger.LogWarning("Job {Type} skipped: the account that queued it may no longer start access.", envelope.JobType.Name);
                scope.ServiceProvider.GetService<ISecurityAuditLog>()?.Record(new SecurityAuditEvent
                {
                    Category = SecurityAuditCategories.Authorization,
                    Action = "job.refused",
                    Outcome = SecurityAuditOutcomes.Denied,
                    Actor = envelope.Actor,
                    Target = envelope.JobType.Name,
                    TenantId = envelope.TenantId,
                    CorrelationId = envelope.CorrelationId,
                });
                continue;
            }

            try
            {
                // The queuer's roles as the identity store holds them now: a job reads them when it starts, never from the queue.
                if (envelope.InitiatorId is { } roleOwner && scope.ServiceProvider.GetService<JobContext>() is { } running)
                    running.Roles = await LoadInitiatorRolesAsync(scope.ServiceProvider, roleOwner, ct);

                // Resolve via the closed generic IBackgroundJob<TArgs> interface
                // so we can dispatch through the interface without dynamic/DLR.
                var jobInterface = typeof(IBackgroundJob<>).MakeGenericType(envelope.ArgsType);
                var job = scope.ServiceProvider.GetRequiredService(jobInterface);
                var invoker = s_jobInvokers.GetOrAdd(envelope.ArgsType, CompileJobInvoker);
                await invoker(job, envelope.Args, ct);
                ModulusMeters.JobsCompleted.Add(1);
            }
            catch (Exception ex)
            {
                // A failed job runs again after a back-off, up to MaxAttempts, so a transient outage does not drop it. A job must be
                // safe to run again: the same arguments can arrive twice after a failure.
                if (envelope.Attempt < MaxAttempts)
                {
                    logger.LogWarning(ex, "Job {Type} failed on attempt {Attempt} of {Max}; retrying.",
                        envelope.JobType.Name, envelope.Attempt, MaxAttempts);
                    RequeueAfterBackoff(envelope with { Attempt = envelope.Attempt + 1 });
                }
                else
                {
                    ModulusMeters.JobsFailed.Add(1);
                    logger.LogError(ex, "Job {Type} failed after {Attempts} attempts",
                        envelope.JobType.Name, envelope.Attempt);
                }
            }
        }
    }

    /// <summary>Attempts per job (the first run included).</summary>
    internal const int MaxAttempts = 3;

    /// <summary>The first back-off; each retry waits twice as long as the one before.</summary>
    internal static readonly TimeSpan RetryBackoffBase = TimeSpan.FromSeconds(5);

    /// <summary>Puts a failed job back on the queue once its back-off has passed. Runs off the worker loop so a retry does not stall it.</summary>
    private void RequeueAfterBackoff(JobEnvelope retry)
    {
        var delay = TimeSpan.FromTicks(RetryBackoffBase.Ticks * (1L << (retry.Attempt - 2)));
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay);
                await _channel.Writer.WriteAsync(retry);
                ModulusMeters.JobsQueueDepth.Add(1);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Failed to requeue job {JobType} for attempt {Attempt}", retry.JobType.Name, retry.Attempt);
            }
        });
    }

    private Guid? ResolveTenantId()
        => sp.GetService<ICurrentTenant>() is { IsHost: false, TenantId: { } tenantId }
            ? tenantId
            : null;

    private string? ResolveCorrelationId()
        => sp.GetService<ICorrelationContext>()?.CorrelationId;

    // A person who queued the job is the actor; otherwise the job runs as the system, named by its job type (ad hoc jobs).
    private static string ResolveActor(Type jobType, Guid? initiatorId)
        => initiatorId is { } id ? JobActor.ForPerson(id) : JobActor.ForSystem(jobType.Name);

    // The queuer's roles now. An unknown person or a missing directory gives no roles, which refuses every role grant (fail closed).
    internal static async Task<IReadOnlyCollection<string>> LoadInitiatorRolesAsync(IServiceProvider services, Guid userId, CancellationToken ct)
    {
        var directory = services.GetService<IUserRoleDirectory>();
        if (directory is null)
            return [];
        return (await directory.GetRolesAsync(userId, ct))?.ToArray() ?? [];
    }

    // The person who queued the job, when a signed-in person did. Inside a request the caller is the request's own: the queue is a singleton,
    // so its provider holds no scoped user (resolving one there throws in Development). Outside a request the queue's provider is read, as
    // before. Recurring jobs (AddRecurring) run as the system and carry none.
    private Guid? ResolveInitiatorId()
    {
        var requestServices = sp.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()?.HttpContext?.RequestServices;
        var user = requestServices is not null
            ? requestServices.GetService<ICurrentUser>()
            : sp.GetService<ICurrentUser>();
        return user is { IsAuthenticated: true, UserId: { } userId } ? userId : null;
    }

    // The agent role acting for that person, when the queuing request came through an agent (A9-1): the request's act claim.
    private string? ResolveAgentId() => AgentOf(sp);

    internal static string? AgentOf(IServiceProvider services)
    {
        var agent = services.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()?.HttpContext?.User.FindFirst("act")?.Value;
        return string.IsNullOrWhiteSpace(agent) ? null : agent;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type,
        Func<object, object, CancellationToken, Task>> s_jobInvokers = new();

    private static Func<object, object, CancellationToken, Task> CompileJobInvoker(Type argsType)
    {
        var jobType = typeof(IBackgroundJob<>).MakeGenericType(argsType);
        var method = jobType.GetMethod("ExecuteAsync")!;
        var jobParam = System.Linq.Expressions.Expression.Parameter(typeof(object), "job");
        var argParam = System.Linq.Expressions.Expression.Parameter(typeof(object), "args");
        var ctParam = System.Linq.Expressions.Expression.Parameter(typeof(CancellationToken), "ct");
        var castJob = System.Linq.Expressions.Expression.Convert(jobParam, jobType);
        var castArg = System.Linq.Expressions.Expression.Convert(argParam, argsType);
        var call = System.Linq.Expressions.Expression.Call(castJob, method, castArg, ctParam);
        return System.Linq.Expressions.Expression.Lambda<Func<object, object, CancellationToken, Task>>(
            call, jobParam, argParam, ctParam).Compile();
    }
}
