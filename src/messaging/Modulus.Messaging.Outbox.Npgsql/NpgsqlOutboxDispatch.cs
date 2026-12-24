using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NpgsqlTypes;

namespace Modulus.Messaging.Outbox.Npgsql;

/// <summary>
/// Sends committed outbox rows. A round claims a batch under a lease (rows another dispatcher holds are skipped), sends
/// each to the transport and deletes it after its send. A crash between send and delete sends the message again, so
/// consumers must be idempotent (at-least-once, with the inbox for dedup).
/// </summary>
public static class NpgsqlOutboxDispatch
{
    /// <summary>Consecutive failed sends after which a round stops: the broker itself is the likely cause.</summary>
    private const int FailuresBeforeBackingOff = 5;

    /// <summary>Claims up to <see cref="NpgsqlOutboxOptions.BatchSize"/> rows, sends them and returns how many were sent.</summary>
    public static Task<int> DispatchOnceAsync(
        NpgsqlDataSource dataSource,
        IMessageTransport transport,
        NpgsqlOutboxOptions options,
        CancellationToken cancellationToken) =>
        DispatchOnceAsync(dataSource, transport, options, NullLogger.Instance, cancellationToken);

    /// <summary>
    /// Claims up to <see cref="NpgsqlOutboxOptions.BatchSize"/> rows, sends them and returns how many were sent. A send
    /// that fails does not stop the others: the row waits and is tried again, and is parked after
    /// <see cref="NpgsqlOutboxOptions.MaxSendAttempts"/> failures.
    /// </summary>
    public static async Task<int> DispatchOnceAsync(
        NpgsqlDataSource dataSource,
        IMessageTransport transport,
        NpgsqlOutboxOptions options,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        options.Validate();
        var table = options.Table;
        var token = Guid.NewGuid();

        var rows = new List<Row>();
        await using (var claim = dataSource.CreateCommand(NpgsqlOutboxSql.Claim(table)))
        {
            claim.Parameters.AddWithValue("batch", options.BatchSize);
            claim.Parameters.AddWithValue("token", token);
            claim.Parameters.AddWithValue("lease_ms", options.LeaseDuration.TotalMilliseconds);
            await using var reader = await claim.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(new Row(
                    reader.GetInt64(0),
                    reader.GetGuid(1),
                    reader.GetString(2),
                    await reader.IsDBNullAsync(3, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetInt32(7)));
            }
        }

        var sent = 0;
        var consecutiveFailures = 0;
        // UPDATE ... RETURNING promises no order: send in insert order.
        foreach (var row in rows.OrderBy(r => r.Id))
        {
            if (consecutiveFailures >= FailuresBeforeBackingOff)
            {
                // Untried rows go back without counting an attempt.
                await ExecuteForRowAsync(dataSource, NpgsqlOutboxSql.Release(table), row.Id, token, cancellationToken).ConfigureAwait(false);
                continue;
            }

            MessageEnvelope envelope;
            try
            {
                if (!TryRebuild(row, out envelope))
                {
                    await FailAsync(dataSource, table, row, token, row.Attempts, "The message cannot be rebuilt.", delay: null, cancellationToken).ConfigureAwait(false);
                    OutboxMetrics.Parked(row.Endpoint);
                    logger.LogError("Parked outbox message {MessageId}: it cannot be rebuilt as {MessageType}", row.MessageId, row.MessageType);
                    continue;
                }
            }
            catch (Exception exception)
            {
                await FailAsync(dataSource, table, row, token, row.Attempts, Describe(exception), delay: null, cancellationToken).ConfigureAwait(false);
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
                TimeSpan? delay = attempts >= options.MaxSendAttempts ? null : options.DelayAfter(attempts);
                await FailAsync(dataSource, table, row, token, attempts, Describe(exception), delay, cancellationToken).ConfigureAwait(false);
                if (delay is null)
                {
                    OutboxMetrics.Parked(row.Endpoint);
                }

                logger.LogError(exception, delay is null
                    ? "Parked outbox message {MessageId} after {Attempts} failed sends"
                    : "Sending outbox message {MessageId} failed (attempt {Attempts})", row.MessageId, attempts);
                continue;
            }

            consecutiveFailures = 0;
            // The message is out: a shutdown now must not keep the row, or it is sent again.
            await ExecuteForRowAsync(dataSource, NpgsqlOutboxSql.Delete(table), row.Id, token, CancellationToken.None).ConfigureAwait(false);
            sent++;
        }

        return sent;
    }

    private static async Task FailAsync(
        NpgsqlDataSource dataSource, string table, Row row, Guid token, int attempts, string error, TimeSpan? delay, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(NpgsqlOutboxSql.Fail(table));
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Bigint) { Value = row.Id });
        command.Parameters.Add(new NpgsqlParameter("token", NpgsqlDbType.Uuid) { Value = token });
        command.Parameters.Add(new NpgsqlParameter("attempts", NpgsqlDbType.Integer) { Value = attempts });
        command.Parameters.Add(new NpgsqlParameter("error", NpgsqlDbType.Text) { Value = error });
        command.Parameters.Add(new NpgsqlParameter("delay_ms", NpgsqlDbType.Double) { Value = (object?)delay?.TotalMilliseconds ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string Describe(Exception exception)
    {
        var text = exception.GetType().Name + ": " + exception.Message;
        return text[..Math.Min(text.Length, 2000)];
    }

    private static async Task ExecuteForRowAsync(NpgsqlDataSource dataSource, string sql, long id, Guid token, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Bigint) { Value = id });
        command.Parameters.Add(new NpgsqlParameter("token", NpgsqlDbType.Uuid) { Value = token });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool TryRebuild(Row row, out MessageEnvelope envelope)
    {
        envelope = null!;
        if (MessageTypeAllowList.ResolveWireType(row.MessageType, allowList: null) is not { } type)
        {
            return false;
        }

        try
        {
            var message = JsonSerializer.Deserialize(row.Body, type, NpgsqlOutboxJson.Options);
            if (message is null)
            {
                return false;
            }

            var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(row.Headers, NpgsqlOutboxJson.Options) ?? [];
            envelope = new MessageEnvelope(row.MessageId, row.Endpoint, message, headers, row.ConsumerKey);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private sealed record Row(long Id, Guid MessageId, string Endpoint, string? ConsumerKey, string MessageType, string Body, string Headers, int Attempts);
}
