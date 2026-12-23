using Npgsql;

namespace Modulus.Messaging.Outbox.Npgsql;

internal sealed class NpgsqlParkedOutbox(NpgsqlDataSource dataSource, string table) : IParkedOutbox
{
    public async Task<int> ReplayParkedAsync(string endpoint, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        await using var command = dataSource.CreateCommand(NpgsqlOutboxSql.ReplayParked(table));
        command.Parameters.Add(new NpgsqlParameter<string>("endpoint", endpoint));
        command.Parameters.Add(new NpgsqlParameter<int>("limit", limit));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
