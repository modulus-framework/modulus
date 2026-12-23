namespace Modulus.Observability;

using System.Diagnostics.Metrics;

/// <summary>
/// Metric instruments for Modulus subsystems. Each meter is scoped to a feature area.
/// Use the MeterProviderBuilder's AddMeter() to register these meters with the
/// host's OpenTelemetry metrics provider.
/// </summary>
public static class ModulusMeters
{
    private const string Version = "1.0.0";

    public static readonly Meter Mediator = new("Modulus.Mediator", Version);
    public static readonly Meter Outbox = new("Modulus.Outbox", Version);
    public static readonly Meter Inbox = new("Modulus.Inbox", Version);
    public static readonly Meter Events = new("Modulus.Events", Version);
    public static readonly Meter BackgroundJobs = new("Modulus.BackgroundJobs", Version);
    public static readonly Meter RateLimiting = new("Modulus.RateLimiting", Version);
    public static readonly Meter MultiTenancy = new("Modulus.MultiTenancy", Version);
    public static readonly Meter Caching = new("Modulus.Caching", Version);
    public static readonly Meter Authorization = new("Modulus.Authorization", Version);
    public static readonly Meter Database = new("Modulus.Database", Version);

    public static readonly string[] AllMeters =
    [
        Mediator.Name,
        Outbox.Name,
        Inbox.Name,
        Events.Name,
        BackgroundJobs.Name,
        RateLimiting.Name,
        MultiTenancy.Name,
        Caching.Name,
        Authorization.Name,
        Database.Name,
        // Meters of packages this one does not reference, by name. Listening to a meter nobody creates costs nothing.
        "Modulus.Analytics",
        "Modulus.Identity",
        "Modulus.Messaging",
        "Modulus.Realtime",
        "Modulus.Webhooks",
    ];

    /// <summary>Outbox: count of messages dispatched successfully.</summary>
    public static readonly Counter<long> OutboxDispatched = Outbox.CreateCounter<long>(
        "modulus.outbox.dispatched",
        unit: "1",
        description: "Count of outbox messages successfully dispatched");

    /// <summary>Outbox: count of messages dead-lettered after max retries.</summary>
    public static readonly Counter<long> OutboxDeadLettered = Outbox.CreateCounter<long>(
        "modulus.outbox.dead_lettered",
        unit: "1",
        description: "Count of outbox messages dead-lettered after exhausting retries");

    /// <summary>Outbox: count of transient deferrals (inbox contention) that did not consume retry budget.</summary>
    public static readonly Counter<long> OutboxDeferred = Outbox.CreateCounter<long>(
        "modulus.outbox.deferred",
        unit: "1",
        description: "Count of outbox dispatches deferred due to transient contention");

    // The latest pending depth per outbox source ("ef", "mongo"). Processors are scoped, so the value lives here, process-wide.
    private static readonly Dictionary<string, long> s_outboxDepth = [];

    /// <summary>
    /// Outbox: current pending depth, as an absolute gauge per <c>source</c> tag. Every replica reads the same outbox table, so each
    /// replica reports the whole backlog: aggregate across replicas with <c>max</c>, not <c>sum</c>.
    /// </summary>
    public static readonly ObservableGauge<long> OutboxDepth = Outbox.CreateObservableGauge<long>(
        "modulus.outbox.depth",
        ObserveOutboxDepth,
        unit: "1",
        description: "Current count of pending outbox messages, per outbox source");

    /// <summary>Records an outbox's current pending depth (absolute, replaces the previous value of the same <paramref name="source"/>).</summary>
    public static void ReportOutboxDepth(string source, long depth)
    {
        lock (s_outboxDepth)
            s_outboxDepth[source] = depth;
    }

    private static IEnumerable<Measurement<long>> ObserveOutboxDepth()
    {
        var measurements = new List<Measurement<long>>();
        lock (s_outboxDepth)
        {
            foreach (var (source, depth) in s_outboxDepth)
                measurements.Add(new Measurement<long>(depth, new KeyValuePair<string, object?>("source", source)));
        }

        return measurements;
    }

    /// <summary>Inbox: count of duplicate message attempts (dedup hits).</summary>
    public static readonly Counter<long> InboxDedupHits = Inbox.CreateCounter<long>(
        "modulus.inbox.dedup_hits",
        unit: "1",
        description: "Count of integration events skipped due to previous processing (dedup)");

    /// <summary>Inbox: count of messages dead-lettered after max retries.</summary>
    public static readonly Counter<long> InboxDeadLettered = Inbox.CreateCounter<long>(
        "modulus.inbox.dead_lettered",
        unit: "1",
        description: "Count of inbox messages dead-lettered after exhausting retries");

    /// <summary>Event bus: count of publishes the broker returned as unroutable (mandatory + basic.return).</summary>
    public static readonly Counter<long> EventsUnroutable = Events.CreateCounter<long>(
        "modulus.events.unroutable",
        unit: "1",
        description: "Count of integration event publishes the broker could not route (basic.return)");

    /// <summary>Background jobs: count of jobs started.</summary>
    public static readonly Counter<long> JobsStarted = BackgroundJobs.CreateCounter<long>(
        "modulus.jobs.started",
        unit: "1",
        description: "Count of background jobs started");

    /// <summary>Background jobs: count of jobs completed successfully.</summary>
    public static readonly Counter<long> JobsCompleted = BackgroundJobs.CreateCounter<long>(
        "modulus.jobs.completed",
        unit: "1",
        description: "Count of background jobs completed successfully");

    /// <summary>Background jobs: count of jobs failed.</summary>
    public static readonly Counter<long> JobsFailed = BackgroundJobs.CreateCounter<long>(
        "modulus.jobs.failed",
        unit: "1",
        description: "Count of background jobs that threw an unhandled exception");

    /// <summary>Background jobs: current queue depth (enqueued but not yet started).</summary>
    public static readonly UpDownCounter<long> JobsQueueDepth = BackgroundJobs.CreateUpDownCounter<long>(
        "modulus.jobs.queue_depth",
        unit: "1",
        description: "Current count of enqueued background jobs waiting for a worker");

    /// <summary>Background jobs: current count of recurring job registrations.</summary>
    public static readonly UpDownCounter<long> RecurringJobCount = BackgroundJobs.CreateUpDownCounter<long>(
        "modulus.jobs.recurring_count",
        unit: "1",
        description: "Current count of registered recurring jobs");

    /// <summary>Rate limiting: count of rate-limit rejections.</summary>
    public static readonly Counter<long> RateLimitRejected = RateLimiting.CreateCounter<long>(
        "modulus.rate_limit.rejected",
        unit: "1",
        description: "Count of requests rejected due to rate limit");

    /// <summary>Rate limiting: current count of active partitions.</summary>
    public static readonly UpDownCounter<long> RateLimitPartitions = RateLimiting.CreateUpDownCounter<long>(
        "modulus.rate_limit.partitions",
        unit: "1",
        description: "Current count of active rate-limit partitions");

    /// <summary>Multi-tenancy: count of requests with no tenant resolved (fail-closed path).</summary>
    public static readonly Counter<long> UnresolvedTenant = MultiTenancy.CreateCounter<long>(
        "modulus.tenant.unresolved",
        unit: "1",
        description: "Count of requests where tenant resolution was required but failed");

    // ── Histograms (latency measurements) ──────────────────────────────

    /// <summary>Mediator: handler execution duration (excluding pipeline behaviors).</summary>
    public static readonly Histogram<double> MediatorHandlerDuration = Mediator.CreateHistogram<double>(
        "modulus.mediator.handler.duration",
        unit: "ms",
        description: "Handler execution duration in milliseconds");

    /// <summary>Outbox: time from message creation to dispatch.</summary>
    public static readonly Histogram<double> OutboxDispatchLag = Outbox.CreateHistogram<double>(
        "modulus.outbox.dispatch_lag",
        unit: "ms",
        description: "Elapsed time from outbox message creation to dispatch in milliseconds");

    /// <summary>Events: broker publish duration (time to broker ack).</summary>
    public static readonly Histogram<double> EventsPublishDuration = Events.CreateHistogram<double>(
        "modulus.events.publish.duration",
        unit: "ms",
        description: "Event publish duration (time to broker acknowledgement) in milliseconds");

    /// <summary>Caching: cache lookup duration.</summary>
    public static readonly Histogram<double> CacheLookupDuration = Caching.CreateHistogram<double>(
        "modulus.cache.lookup.duration",
        unit: "ms",
        description: "Cache lookup duration in milliseconds");

    /// <summary>Caching: count of cache hits.</summary>
    public static readonly Counter<long> CacheHits = Caching.CreateCounter<long>(
        "modulus.cache.hits",
        unit: "1",
        description: "Count of cache hits");

    /// <summary>Caching: count of cache misses.</summary>
    public static readonly Counter<long> CacheMisses = Caching.CreateCounter<long>(
        "modulus.cache.misses",
        unit: "1",
        description: "Count of cache misses");

    /// <summary>Authorization: decision evaluation duration.</summary>
    public static readonly Histogram<double> AuthorizationDecisionDuration = Authorization.CreateHistogram<double>(
        "modulus.authorization.decision.duration",
        unit: "ms",
        description: "Authorization decision evaluation duration in milliseconds");

    /// <summary>Authorization: count of permission decisions (allowed).</summary>
    public static readonly Counter<long> AuthorizationAllowed = Authorization.CreateCounter<long>(
        "modulus.authorization.allowed",
        unit: "1",
        description: "Count of authorization decisions that allowed access");

    /// <summary>Authorization: count of permission decisions (denied).</summary>
    public static readonly Counter<long> AuthorizationDenied = Authorization.CreateCounter<long>(
        "modulus.authorization.denied",
        unit: "1",
        description: "Count of authorization decisions that denied access");

    /// <summary>Database: duration of one EF Core command (reader, non-query or scalar), per operation and provider.</summary>
    public static readonly Histogram<double> DatabaseCommandDuration = Database.CreateHistogram<double>(
        "modulus.db.command.duration",
        unit: "ms",
        description: "Duration of an EF Core database command in milliseconds");

    /// <summary>Database: count of EF Core commands that failed.</summary>
    public static readonly Counter<long> DatabaseCommandErrors = Database.CreateCounter<long>(
        "modulus.db.command.errors",
        unit: "1",
        description: "Count of EF Core database commands that threw");

    /// <summary>Mediator: module initialization duration per module.</summary>
    public static readonly Histogram<double> ModuleInitDuration = Mediator.CreateHistogram<double>(
        "modulus.module.init.duration",
        unit: "ms",
        description: "Module initialization duration in milliseconds");
}
