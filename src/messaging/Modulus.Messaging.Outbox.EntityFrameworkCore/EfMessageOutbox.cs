using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Modulus.Messaging.Outbox.EntityFrameworkCore;

/// <summary>Writes outgoing messages into the scope's DbContext. They commit or roll back with the caller's transaction.</summary>
internal sealed class EfMessageOutbox<TContext>(TContext db) : IMessageOutbox
    where TContext : DbContext
{
    public Task Add(MessageEnvelope envelope, CancellationToken cancellationToken) => Insert(envelope, deliverAt: null, scheduleToken: null, cancellationToken);

    public Task AddScheduled(MessageEnvelope envelope, DateTimeOffset deliverAt, Guid scheduleToken, CancellationToken cancellationToken) =>
        Insert(envelope, deliverAt.UtcDateTime, scheduleToken, cancellationToken);

    public Task<bool> CancelScheduled(Guid scheduleToken, CancellationToken cancellationToken) =>
        CancelRowsAsync(scheduleToken, cancellationToken);

    private async Task<bool> CancelRowsAsync(Guid scheduleToken, CancellationToken cancellationToken)
    {
        // Rows added in this scope but not saved yet are only in the change tracker: detach them, so a cancel
        // after a partial schedule leaves nothing for SaveChanges to write.
        foreach (var entry in db.ChangeTracker.Entries<OutboxRecord>().Where(e => e.State == EntityState.Added && e.Entity.ScheduleToken == scheduleToken).ToList())
        {
            entry.State = EntityState.Detached;
        }

        // A claimed row (LockToken set) is already on its way out, so it is left alone.
        var deleted = await db.Set<OutboxRecord>()
            .Where(r => r.ScheduleToken == scheduleToken && r.LockToken == null)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        return deleted > 0;
    }

    private static long s_lastEnqueued;

    // Strictly increasing by at least a microsecond (the coarsest precision of the supported databases), so two rows
    // added by this process never tie and dispatch keeps their order.
    private static DateTime NextEnqueueTime(long notBefore)
    {
        while (true)
        {
            var last = Interlocked.Read(ref s_lastEnqueued);
            var next = Math.Max(Math.Max(DateTime.UtcNow.Ticks, notBefore), last + 10);
            if (Interlocked.CompareExchange(ref s_lastEnqueued, next, last) == last)
            {
                return new DateTime(next, DateTimeKind.Utc);
            }
        }
    }

    // Keys already looked up since the last save: later messages of them are stamped after the first by this process.
    private readonly HashSet<(string Endpoint, string Key)> _lookedUp = [];

    // EF runs one query at a time per context, and callers may publish several messages at once. Never disposed: it holds
    // no handle unless AvailableWaitHandle is read.
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Another replica's clock may be ahead of this one. A message of a key must not be stamped before one of that key
    // which is already waiting, or it would overtake it.
    private async Task<long> NotBefore(string endpoint, string? partitionKey, CancellationToken cancellationToken)
    {
        if (partitionKey is null || !_lookedUp.Add((endpoint, partitionKey)))
        {
            return 0;
        }

        var newest = await db.Set<OutboxRecord>()
            .Where(r => r.Endpoint == endpoint && r.PartitionKey == partitionKey)
            .MaxAsync(r => (DateTime?)r.EnqueuedAt, cancellationToken)
            .ConfigureAwait(false);
        return newest is { } time ? time.Ticks + 10 : 0;
    }

    private static string? PartitionKeyOf(MessageEnvelope envelope) =>
        envelope.Headers.TryGetValue(MessagingHeaders.PartitionKey, out var key)
            ? key[..Math.Min(key.Length, MessagingOutboxModelBuilderExtensions.PartitionKeyLength)]
            : null;

    private async Task Insert(MessageEnvelope envelope, DateTime? deliverAt, Guid? scheduleToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var type = envelope.Message.GetType();
        var partitionKey = PartitionKeyOf(envelope);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var notBefore = await NotBefore(envelope.Endpoint, partitionKey, cancellationToken).ConfigureAwait(false);
            db.Set<OutboxRecord>().Add(new OutboxRecord
            {
                MessageId = envelope.MessageId,
                Endpoint = envelope.Endpoint,
                ConsumerKey = envelope.ConsumerKey,
                MessageType = envelope.WireType ?? MessageUrn.Of(type),
                Body = JsonSerializer.Serialize(envelope.Message, type),
                Headers = JsonSerializer.Serialize(new Dictionary<string, string>(envelope.Headers, StringComparer.Ordinal)),
                EnqueuedAt = NextEnqueueTime(notBefore),
                PartitionKey = partitionKey,
                DeliverAt = deliverAt,
                ScheduleToken = scheduleToken,
            });
        }
        finally
        {
            _gate.Release();
        }
    }
}
