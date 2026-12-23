namespace Modulus.Messaging.Outbox.Npgsql;

/// <summary>SQL of the Npgsql outbox table. The table name is checked by <see cref="NpgsqlOutboxOptions"/> before it gets here.</summary>
internal static class NpgsqlOutboxSql
{
    public static string Schema(string table) => $"""
        CREATE TABLE IF NOT EXISTS {table} (
            id bigserial PRIMARY KEY,
            message_id uuid NOT NULL,
            endpoint text NOT NULL,
            consumer_key text NULL,
            message_type text NOT NULL,
            body text NOT NULL,
            headers text NOT NULL,
            enqueued_at timestamptz NOT NULL DEFAULT now(),
            deliver_at timestamptz NULL,
            schedule_token uuid NULL,
            lock_token uuid NULL,
            locked_until timestamptz NULL,
            parked boolean NOT NULL DEFAULT false,
            attempts integer NOT NULL DEFAULT 0,
            next_attempt_at timestamptz NULL,
            partition_key text NULL,
            last_error text NULL
        );
        ALTER TABLE {table} ADD COLUMN IF NOT EXISTS attempts integer NOT NULL DEFAULT 0;
        ALTER TABLE {table} ADD COLUMN IF NOT EXISTS next_attempt_at timestamptz NULL;
        ALTER TABLE {table} ADD COLUMN IF NOT EXISTS partition_key text NULL;
        ALTER TABLE {table} ADD COLUMN IF NOT EXISTS last_error text NULL;
        CREATE INDEX IF NOT EXISTS {table}_ready_idx ON {table} (enqueued_at, id) WHERE NOT parked;
        CREATE INDEX IF NOT EXISTS {table}_schedule_idx ON {table} (schedule_token) WHERE schedule_token IS NOT NULL;
        CREATE INDEX IF NOT EXISTS {table}_partition_idx ON {table} (endpoint, partition_key, id) WHERE partition_key IS NOT NULL;
        """;

    /// <summary>
    /// True when the table in the current schema has every column and index <see cref="Schema"/> adds. A test compares the two.
    /// </summary>
    public static string SchemaIsCurrent(string table) => $"""
        SELECT to_regclass(quote_ident(current_schema()) || '.{table}_ready_idx') IS NOT NULL
           AND to_regclass(quote_ident(current_schema()) || '.{table}_schedule_idx') IS NOT NULL
           AND to_regclass(quote_ident(current_schema()) || '.{table}_partition_idx') IS NOT NULL
           AND (SELECT count(*) FROM pg_attribute
                WHERE attrelid = to_regclass(quote_ident(current_schema()) || '.{table}')
                  AND attname IN ('attempts', 'next_attempt_at', 'partition_key', 'last_error')
                  AND NOT attisdropped) = 4
        """;

    public static string ReplayParked(string table) => $"""
        UPDATE {table}
        SET parked = false, attempts = 0, next_attempt_at = NULL
        WHERE parked AND id IN (
            SELECT id FROM {table} WHERE parked AND endpoint = @endpoint ORDER BY id LIMIT @limit)
        """;

    public static string Insert(string table) =>
        $"""
        INSERT INTO {table} (message_id, endpoint, consumer_key, message_type, body, headers, deliver_at, schedule_token, partition_key)
        VALUES (@message_id, @endpoint, @consumer_key, @message_type, @body, @headers, @deliver_at, @schedule_token, @partition_key)
        """;

    public static string CancelScheduled(string table) =>
        $"DELETE FROM {table} WHERE schedule_token = @schedule_token AND lock_token IS NULL";

    /// <summary>
    /// Claims up to @batch ready rows under a lease, skipping rows another dispatcher holds (FOR UPDATE SKIP LOCKED). A
    /// row with a partition key waits until every earlier due row of its endpoint and key is gone, which keeps order.
    /// </summary>
    public static string Claim(string table) => $"""
        WITH claimed AS (
            SELECT q.id FROM {table} AS q
            WHERE NOT q.parked
              AND (q.locked_until IS NULL OR q.locked_until < now())
              AND (q.deliver_at IS NULL OR q.deliver_at <= now())
              AND (q.next_attempt_at IS NULL OR q.next_attempt_at <= now())
              AND (q.partition_key IS NULL OR NOT EXISTS (
                    SELECT 1 FROM {table} AS p
                    WHERE p.endpoint = q.endpoint
                      AND p.partition_key = q.partition_key
                      AND NOT p.parked
                      AND (p.deliver_at IS NULL OR p.deliver_at <= now())
                      AND p.id < q.id))
            ORDER BY q.enqueued_at, q.id
            LIMIT @batch
            FOR UPDATE OF q SKIP LOCKED)
        UPDATE {table} AS o
        SET lock_token = @token,
            locked_until = now() + (@lease_ms * interval '1 millisecond')
        FROM claimed
        WHERE o.id = claimed.id
        RETURNING o.id, o.message_id, o.endpoint, o.consumer_key, o.message_type, o.body, o.headers, o.attempts
        """;

    /// <summary>Records a failed row: parked when @delay_ms is null, else tried again after that delay.</summary>
    public static string Fail(string table) => $"""
        UPDATE {table}
        SET attempts = @attempts,
            last_error = @error,
            parked = @delay_ms IS NULL,
            next_attempt_at = now() + (@delay_ms * interval '1 millisecond'),
            lock_token = NULL,
            locked_until = NULL
        WHERE id = @id AND lock_token = @token
        """;

    public static string Release(string table) =>
        $"UPDATE {table} SET lock_token = NULL, locked_until = NULL WHERE id = @id AND lock_token = @token";

    public static string Delete(string table) =>
        $"DELETE FROM {table} WHERE id = @id AND lock_token = @token";
}
