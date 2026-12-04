using Npgsql;

public static class BookingSchema
{
    public static async Task ApplyAsync(NpgsqlDataSource source)
    {
        await using var connection = await source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS booking_schema_versions (version INTEGER PRIMARY KEY, applied_at TIMESTAMPTZ NOT NULL DEFAULT now());
            ALTER TABLE bookings ADD COLUMN IF NOT EXISTS hold_id UUID;
            ALTER TABLE bookings ADD COLUMN IF NOT EXISTS hold_operation_id UUID;
            ALTER TABLE bookings ADD COLUMN IF NOT EXISTS version BIGINT NOT NULL DEFAULT 1;
            ALTER TABLE bookings ADD COLUMN IF NOT EXISTS last_error TEXT;
            ALTER TABLE bookings DROP CONSTRAINT IF EXISTS bookings_status_check;
            ALTER TABLE bookings ADD CONSTRAINT bookings_status_check CHECK (status IN ('PENDING', 'PENDING_HOLD', 'AWAITING_PAYMENT', 'CONFIRMED', 'CANCELLED', 'EXPIRED', 'REFUND_PENDING', 'REFUNDED'));
            ALTER TABLE bookings ADD COLUMN IF NOT EXISTS payment_id BIGINT;
            CREATE TABLE IF NOT EXISTS booking_saga_states (
                booking_id BIGINT PRIMARY KEY REFERENCES bookings(id), operation_id UUID NOT NULL UNIQUE,
                request_payload JSONB NOT NULL DEFAULT '{}'::jsonb,
                state VARCHAR(30) NOT NULL, attempts INTEGER NOT NULL DEFAULT 0,
                next_retry_at TIMESTAMPTZ NOT NULL DEFAULT now(), last_error TEXT,
                updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            ALTER TABLE booking_saga_states ADD COLUMN IF NOT EXISTS request_payload JSONB NOT NULL DEFAULT '{}'::jsonb;
            CREATE TABLE IF NOT EXISTS booking_payment_events (
                event_id UUID PRIMARY KEY, booking_id BIGINT NOT NULL, payment_id BIGINT NOT NULL,
                status VARCHAR(20) NOT NULL, amount NUMERIC(12,2) NOT NULL,
                currency VARCHAR(3) NOT NULL, processed_at TIMESTAMPTZ,
                attempts INTEGER NOT NULL DEFAULT 0, next_retry_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                last_error TEXT, received_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS booking_payment_pending_idx ON booking_payment_events(next_retry_at) WHERE processed_at IS NULL;
            CREATE TABLE IF NOT EXISTS idempotency_keys (
                actor_id BIGINT NOT NULL, operation VARCHAR(80) NOT NULL, key_hash CHAR(64) NOT NULL,
                request_hash CHAR(64) NOT NULL, booking_id BIGINT NOT NULL REFERENCES bookings(id),
                created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                expires_at TIMESTAMPTZ NOT NULL DEFAULT now() + interval '24 hours',
                PRIMARY KEY(actor_id, operation, key_hash)
            );
            INSERT INTO booking_schema_versions(version) VALUES (1) ON CONFLICT DO NOTHING;
            """, connection, transaction);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }
}
