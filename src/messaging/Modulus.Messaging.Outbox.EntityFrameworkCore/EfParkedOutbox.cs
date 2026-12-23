using Microsoft.EntityFrameworkCore;

namespace Modulus.Messaging.Outbox.EntityFrameworkCore;

internal sealed class EfParkedOutbox<TContext>(TContext db) : IParkedOutbox
    where TContext : DbContext
{
    public async Task<int> ReplayParkedAsync(string endpoint, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var rows = db.Set<OutboxRecord>();
        var ids = await rows
            .Where(r => r.Parked && r.Endpoint == endpoint)
            .OrderBy(r => r.EnqueuedAt)
            .ThenBy(r => r.MessageId)
            .Select(r => r.MessageId)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return await rows
            .Where(r => r.Parked && ids.Contains(r.MessageId))
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Parked, false)
                .SetProperty(r => r.Attempts, 0)
                .SetProperty(r => r.NextAttemptAt, (DateTime?)null), cancellationToken)
            .ConfigureAwait(false);
    }
}
