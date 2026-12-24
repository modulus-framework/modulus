using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Modulus.Messaging.Outbox.EntityFrameworkCore;

/// <summary>
/// Sends committed outbox rows. Each round claims a batch under a lease, sends it to the transport and deletes
/// each row after its send. A crash between send and delete sends the message again, so consumers must be
/// idempotent (at-least-once, with the inbox for dedup).
/// </summary>
public static class OutboxDispatch
{
    /// <summary>Consecutive failed sends after which a round stops: the broker itself is the likely cause.</summary>
    private const int FailuresBeforeBackingOff = 5;

    /// <summary>Claims up to <paramref name="batchSize"/> rows, sends them and returns how many were sent.</summary>
    public static Task<int> DispatchOnceAsync<TContext>(
        TContext db,
        IMessageTransport transport,
        int batchSize,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
        where TContext : DbContext =>
        DispatchOnceAsync(db, transport, new EfOutboxOptions { BatchSize = batchSize, LeaseDuration = leaseDuration }, NullLogger.Instance, cancellationToken);

    /// <summary>
    /// Claims up to <see cref="EfOutboxOptions.BatchSize"/> rows, sends them and returns how many were sent. A send that
    /// fails does not stop the others: the row waits and is tried again, and is parked after
    /// <see cref="EfOutboxOptions.MaxSendAttempts"/> failures.
    /// </summary>
    public static async Task<int> DispatchOnceAsync<TContext>(
        TContext db,
        IMessageTransport transport,
        EfOutboxOptions options,
        ILogger logger,
        CancellationToken cancellationToken)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        if (options.BatchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "BatchSize must be positive.");
        }

        var rows = db.Set<OutboxRecord>();
        var now = DateTime.UtcNow;
        var candidates = await Ready(rows, now)
            .OrderBy(r => r.EnqueuedAt)
            .ThenBy(r => r.MessageId)
            .Select(r => r.MessageId)
            .Take(options.BatchSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return 0;
        }

        // Claim: only rows still unclaimed get our token, so two dispatchers never send the same row twice in one lease.
        var token = Guid.NewGuid();
        await rows
            .Where(r => candidates.Contains(r.MessageId) && !r.Parked && (r.LockedUntil == null || r.LockedUntil < now) &&
                (r.DeliverAt == null || r.DeliverAt <= now) && (r.NextAttemptAt == null || r.NextAttemptAt <= now))
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.LockToken, token)
                .SetProperty(r => r.LockedUntil, now + options.LeaseDuration), cancellationToken)
            .ConfigureAwait(false);

        var claimed = await rows
            .AsNoTracking()
            .Where(r => r.LockToken == token)
            .OrderBy(r => r.EnqueuedAt)
            .ThenBy(r => r.MessageId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var sent = 0;
        var consecutiveFailures = 0;
        foreach (var row in claimed)
        {
            var mine = rows.Where(r => r.MessageId == row.MessageId && r.LockToken == token);
            if (consecutiveFailures >= FailuresBeforeBackingOff)
            {
                // Untried rows go back without counting an attempt.
                await mine.ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.LockToken, (Guid?)null)
                    .SetProperty(r => r.LockedUntil, (DateTime?)null), cancellationToken).ConfigureAwait(false);
                continue;
            }

            MessageEnvelope envelope;
            try
            {
                if (!TryRebuild(row, out envelope))
                {
                    await FailAsync(mine, row.Attempts, "The message type cannot be resolved.", nextAttempt: null, cancellationToken).ConfigureAwait(false);
                    OutboxMetrics.Parked(row.Endpoint);
                    logger.LogError("Parked outbox message {MessageId}: its type {MessageType} cannot be resolved", row.MessageId, row.MessageType);
                    continue;
                }
            }
            catch (Exception exception)
            {
                await FailAsync(mine, row.Attempts, Describe(exception), nextAttempt: null, cancellationToken).ConfigureAwait(false);
                OutboxMetrics.Parked(row.Endpoint);
                logger.LogError(exception, "Parked outbox message {MessageId}: it cannot be rebuilt", row.MessageId);
                continue;
            }

            try
            {
                await transport.Send(envelope, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                consecutiveFailures++;
                var attempts = row.Attempts + 1;
                DateTime? next = attempts >= options.MaxSendAttempts ? null : DateTime.UtcNow + Delay(options, attempts);
                await FailAsync(mine, attempts, Describe(exception), next, cancellationToken).ConfigureAwait(false);
                if (next is null)
                {
                    OutboxMetrics.Parked(row.Endpoint);
                }

                logger.LogError(exception, next is null
                    ? "Parked outbox message {MessageId} after {Attempts} failed sends"
                    : "Sending outbox message {MessageId} failed (attempt {Attempts})", row.MessageId, attempts);
                continue;
            }

            consecutiveFailures = 0;
            // The message is out: a shutdown now must not keep the row, or it is sent again.
            await mine.ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            sent++;
        }

        return sent;
    }

    // A row with a partition key waits until every earlier due row of its endpoint and key is gone, so a retried row
    // holds back the ones behind it and competing dispatchers cannot overtake each other.
    private static IQueryable<OutboxRecord> Ready(DbSet<OutboxRecord> rows, DateTime now) =>
        rows.Where(r => !r.Parked && (r.LockedUntil == null || r.LockedUntil < now) && (r.DeliverAt == null || r.DeliverAt <= now) &&
            (r.NextAttemptAt == null || r.NextAttemptAt <= now) &&
            (r.PartitionKey == null || !rows.Any(p => p.Endpoint == r.Endpoint && p.PartitionKey == r.PartitionKey && !p.Parked &&
                (p.DeliverAt == null || p.DeliverAt <= now) && p.EnqueuedAt < r.EnqueuedAt)));

    private static Task<int> FailAsync(IQueryable<OutboxRecord> row, int attempts, string error, DateTime? nextAttempt, CancellationToken cancellationToken) =>
        row.ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Attempts, attempts)
            .SetProperty(r => r.LastError, error)
            .SetProperty(r => r.NextAttemptAt, nextAttempt)
            .SetProperty(r => r.Parked, nextAttempt == null)
            .SetProperty(r => r.LockToken, (Guid?)null)
            .SetProperty(r => r.LockedUntil, (DateTime?)null), cancellationToken);

    private static TimeSpan Delay(EfOutboxOptions options, int attempts) =>
        TimeSpan.FromTicks((long)Math.Min(options.MaxRetryDelay.Ticks, options.RetryDelay.Ticks * Math.Pow(2, Math.Min(attempts - 1, 30))));

    private static string Describe(Exception exception)
    {
        var text = exception.GetType().Name + ": " + exception.Message;
        return text[..Math.Min(text.Length, MessagingOutboxModelBuilderExtensions.LastErrorLength)];
    }

    private static bool TryRebuild(OutboxRecord row, out MessageEnvelope envelope)
    {
        envelope = null!;
        // A URN (or, for rows written before this change, an assembly-qualified name) resolves to the loaded type that carries it.
        var type = MessageTypeAllowList.ResolveWireType(row.MessageType, allowList: null);
        if (type is null)
        {
            return false;
        }

        var message = JsonSerializer.Deserialize(row.Body, type);
        if (message is null)
        {
            return false;
        }

        var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(row.Headers) ?? [];
        envelope = new MessageEnvelope(row.MessageId, row.Endpoint, message, headers, row.ConsumerKey);
        return true;
    }
}
