namespace Modulus.AI.Connector.EntityFrameworkCore;

using System.Buffers.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modulus.AI.Connector.Data;

/// <summary>
/// Reads the <c>ai_changes</c> journal of every module context. Each context numbers its own rows, so the cursor holds
/// one position per context (base64url JSON); contexts are merged oldest first without ever skipping a row of one.
/// The cursor also notes how far in time it has read, so one that the purge may have overtaken is refused.
/// </summary>
internal sealed class EfAiChangeFeed(
    IEnumerable<DbContext> contexts,
    IOptions<AiChangeJournalOptions>? options = null,
    TimeProvider? time = null) : IAiChangeFeed
{
    // No context type name starts with '@'.
    private const string ReadUpTo = "@at";

    public async Task<AiJournalPage> ReadAsync(
        Guid tenantId, string? cursor, int max, DateTimeOffset settledBefore, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        var positions = Decode(cursor);
        var journal = options?.Value ?? new AiChangeJournalOptions();
        var purges = journal.PurgeInterval > TimeSpan.Zero;
        var retention = journal.Retention;
        var cutoff = (time ?? TimeProvider.System).GetUtcNow() - retention;
        // With the purge off a cursor only expires if rows it had not reached were purged before it was turned off.
        if (positions.Count > 0
            && (!positions.TryGetValue(ReadUpTo, out var readUpTo)
                || (readUpTo < cutoff.ToUnixTimeSeconds() && (purges || !await HoldsRowsUpToAsync(tenantId, readUpTo, ct)))))
        {
            throw new AiCursorExpiredException();
        }

        // A first read starts past the rows that have expired or are about to (the purge only runs now and then), so that
        // the cursor it returns is still good for the next page.
        if (purges && positions.Count == 0)
            positions = await PositionsBeforeAsync(tenantId, (cutoff + (retention / 30)).UtcDateTime, ct);

        var settled = settledBefore.UtcDateTime;

        // Per context: the next rows in sequence order, cut at the first unsettled one (a lower sequence may still be
        // committing behind it, so nothing after it is safe to hand out yet).
        var queues = new List<(string Name, Queue<AiChangeRecord> Rows)>();
        var more = false;
        foreach (var context in Journaled())
        {
            var name = NameOf(context);
            var after = positions.GetValueOrDefault(name);
            var rows = await context.Set<AiChangeRecord>().AsNoTracking()
                .Where(c => c.TenantId == tenantId && c.Sequence > after)
                .OrderBy(c => c.Sequence)
                .Take(max + 1)
                .ToListAsync(ct);
            var ready = rows.TakeWhile(r => r.OccurredAt <= settled).ToList();
            more |= ready.Count > max;
            queues.Add((name, new Queue<AiChangeRecord>(ready)));
        }

        var changes = new List<AiJournalChange>(max);
        while (changes.Count < max)
        {
            var next = queues.Where(q => q.Rows.Count > 0).OrderBy(q => q.Rows.Peek().OccurredAt).FirstOrDefault();
            if (next.Rows is null)
                break;

            var row = next.Rows.Dequeue();
            positions[next.Name] = row.Sequence;
            changes.Add(new AiJournalChange(
                row.ResourceType, row.ResourceId, row.Kind, new DateTimeOffset(DateTime.SpecifyKind(row.OccurredAt, DateTimeKind.Utc))));
        }

        var hasMore = more || queues.Any(q => q.Rows.Count > 0);
        // With more to read, what is unread is as old as the last row returned; otherwise it is newer than the settle point.
        positions[ReadUpTo] = (hasMore && changes.Count > 0 ? changes[^1].OccurredAt : settledBefore).ToUnixTimeSeconds();
        return new AiJournalPage(changes, Encode(positions), hasMore);
    }

    public async Task<string> GetHeadAsync(Guid tenantId, CancellationToken ct = default)
    {
        var positions = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var context in Journaled())
        {
            var head = await context.Set<AiChangeRecord>().AsNoTracking()
                .Where(c => c.TenantId == tenantId)
                .MaxAsync(c => (long?)c.Sequence, ct);
            if (head is { } sequence)
                positions[NameOf(context)] = sequence;
        }

        return Encode(positions);
    }

    // The purge deletes oldest first, so while a row the cursor has passed is still there, none after it was purged.
    private async Task<bool> HoldsRowsUpToAsync(Guid tenantId, long unixSeconds, CancellationToken ct)
    {
        var before = DateTimeOffset.FromUnixTimeSeconds(unixSeconds + 1).UtcDateTime;
        foreach (var context in Journaled())
        {
            if (await context.Set<AiChangeRecord>().AsNoTracking().AnyAsync(c => c.TenantId == tenantId && c.OccurredAt < before, ct))
                return true;
        }

        return false;
    }

    // Per context: the last row older than the given time.
    private async Task<Dictionary<string, long>> PositionsBeforeAsync(Guid tenantId, DateTime before, CancellationToken ct)
    {
        var positions = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var context in Journaled())
        {
            var last = await context.Set<AiChangeRecord>().AsNoTracking()
                .Where(c => c.TenantId == tenantId && c.OccurredAt < before)
                .MaxAsync(c => (long?)c.Sequence, ct);
            if (last is { } sequence)
                positions[NameOf(context)] = sequence;
        }

        return positions;
    }

    private IEnumerable<DbContext> Journaled()
        => contexts.Where(c => c.Model.FindEntityType(typeof(AiChangeRecord)) is not null).DistinctBy(c => c.GetType());

    private static string NameOf(DbContext context) => context.GetType().Name;

    // Never empty, even before the first change: the platform stores the cursor and sends it back as since=, and an
    // empty value would read as "no cursor".
    internal static string Encode(Dictionary<string, long> positions)
        => System.Buffers.Text.Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(positions));

    internal static Dictionary<string, long> Decode(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
            return new(StringComparer.Ordinal);
        try
        {
            var positions = JsonSerializer.Deserialize<Dictionary<string, long>>(System.Buffers.Text.Base64Url.DecodeFromChars(cursor))
                ?? throw new FormatException("Invalid cursor.");
            return new(positions, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new FormatException("Invalid cursor.", ex);
        }
    }
}
