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
            ALTER TABLE bookings ADD COLUMN IF NOT EXISTS created_by_employee_id BIGINT;
            ALTER TABLE bookings ADD COLUMN IF NOT EXISTS operator_id BIGINT;
            CREATE INDEX IF NOT EXISTS bookings_awaiting_expiry_idx
                ON bookings(hold_expires_at,id) WHERE status='AWAITING_PAYMENT';
            CREATE INDEX IF NOT EXISTS bookings_counter_operator_idx ON bookings(operator_id,created_at DESC)
                WHERE created_by_employee_id IS NOT NULL;
            CREATE TABLE IF NOT EXISTS booking_cancel_requests (
                id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                booking_id BIGINT NOT NULL REFERENCES bookings(id),
                employee_id BIGINT NOT NULL, operator_id BIGINT NOT NULL,
                reason VARCHAR(500) NOT NULL, status VARCHAR(20) NOT NULL DEFAULT 'PENDING_REVIEW'
                    CHECK (status IN ('PENDING_REVIEW','APPROVED','REJECTED')),
                idempotency_key UUID NOT NULL UNIQUE, request_hash CHAR(64) NOT NULL,
                requested_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS booking_cancel_requests_booking_idx ON booking_cancel_requests(booking_id,requested_at DESC);
            CREATE TABLE IF NOT EXISTS booking_refund_requests (
                booking_id BIGINT PRIMARY KEY REFERENCES bookings(id),
                payment_id BIGINT NOT NULL, operation_id UUID NOT NULL UNIQUE,
                reason VARCHAR(200) NOT NULL, amount NUMERIC(12,2) NOT NULL CHECK (amount>0),
                fee NUMERIC(12,2) NOT NULL CHECK (fee>=0),
                requested_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                completed_at TIMESTAMPTZ, attempts INTEGER NOT NULL DEFAULT 0,
                next_retry_at TIMESTAMPTZ NOT NULL DEFAULT now(), last_error TEXT
            );
            CREATE INDEX IF NOT EXISTS booking_refund_pending_idx ON booking_refund_requests(next_retry_at) WHERE completed_at IS NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS booking_cancel_requests_pending_unique ON booking_cancel_requests(booking_id)
                WHERE status='PENDING_REVIEW';
            ALTER TABLE booking_cancel_requests ADD COLUMN IF NOT EXISTS decided_at TIMESTAMPTZ;
            ALTER TABLE booking_cancel_requests ADD COLUMN IF NOT EXISTS decided_by BIGINT;
            ALTER TABLE booking_cancel_requests ADD COLUMN IF NOT EXISTS decision_reason VARCHAR(500);
            CREATE TABLE IF NOT EXISTS booking_saga_states (
                booking_id BIGINT PRIMARY KEY REFERENCES bookings(id), operation_id UUID NOT NULL UNIQUE,
                request_payload JSONB NOT NULL DEFAULT '{}'::jsonb,
                state VARCHAR(30) NOT NULL, attempts INTEGER NOT NULL DEFAULT 0,
                next_retry_at TIMESTAMPTZ NOT NULL DEFAULT now(), last_error TEXT,
                updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            ALTER TABLE booking_saga_states ADD COLUMN IF NOT EXISTS request_payload JSONB NOT NULL DEFAULT '{}'::jsonb;
            ALTER TABLE booking_saga_states ADD COLUMN IF NOT EXISTS correlation_id UUID;
            CREATE INDEX IF NOT EXISTS booking_saga_pending_retry_idx
                ON booking_saga_states(next_retry_at,booking_id) WHERE state='PENDING_HOLD';
            CREATE TABLE IF NOT EXISTS booking_payment_events (
                event_id UUID PRIMARY KEY, booking_id BIGINT NOT NULL, payment_id BIGINT NOT NULL,
                status VARCHAR(20) NOT NULL, amount NUMERIC(12,2) NOT NULL,
                currency VARCHAR(3) NOT NULL, processed_at TIMESTAMPTZ,
                attempts INTEGER NOT NULL DEFAULT 0, next_retry_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                last_error TEXT, received_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS booking_payment_pending_idx ON booking_payment_events(next_retry_at) WHERE processed_at IS NULL;
            ALTER TABLE booking_payment_events ADD COLUMN IF NOT EXISTS correlation_id UUID;
            ALTER TABLE booking_payment_events ADD COLUMN IF NOT EXISTS refunded_amount NUMERIC(12,2);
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
