using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Modulus.Messaging.Outbox.EntityFrameworkCore;

/// <summary>Writes outgoing messages into the scope's DbContext. They commit or roll back with the caller's transaction.</summary>
internal sealed class EfMessageOutbox<TContext>(TContext db) : IMessageOutbox
    where TContext : DbContext
{
    public Task Add(MessageEnvelope envelope, CancellationToken cancellationToken) => Insert(envelope, deliverAt: null, scheduleToken: null);

    public Task AddScheduled(MessageEnvelope envelope, DateTimeOffset deliverAt, Guid scheduleToken, CancellationToken cancellationToken) =>
        Insert(envelope, deliverAt.UtcDateTime, scheduleToken);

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
    private static DateTime NextEnqueueTime()
    {
        while (true)
        {
            var last = Interlocked.Read(ref s_lastEnqueued);
            var next = Math.Max(DateTime.UtcNow.Ticks, last + 10);
            if (Interlocked.CompareExchange(ref s_lastEnqueued, next, last) == last)
            {
                return new DateTime(next, DateTimeKind.Utc);
            }
        }
    }

    private static string? PartitionKeyOf(MessageEnvelope envelope) =>
        envelope.Headers.TryGetValue(MessagingHeaders.PartitionKey, out var key)
            ? key[..Math.Min(key.Length, MessagingOutboxModelBuilderExtensions.PartitionKeyLength)]
            : null;

    private Task Insert(MessageEnvelope envelope, DateTime? deliverAt, Guid? scheduleToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var type = envelope.Message.GetType();
        db.Set<OutboxRecord>().Add(new OutboxRecord
        {
            MessageId = envelope.MessageId,
            Endpoint = envelope.Endpoint,
            ConsumerKey = envelope.ConsumerKey,
            MessageType = envelope.WireType ?? MessageUrn.Of(type),
            Body = JsonSerializer.Serialize(envelope.Message, type),
            Headers = JsonSerializer.Serialize(new Dictionary<string, string>(envelope.Headers, StringComparer.Ordinal)),
            EnqueuedAt = NextEnqueueTime(),
            PartitionKey = PartitionKeyOf(envelope),
            DeliverAt = deliverAt,
            ScheduleToken = scheduleToken,
        });
        return Task.CompletedTask;
    }
}
