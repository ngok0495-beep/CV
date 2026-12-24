using Npgsql;

public static class PaymentSchema
{
    public static async Task ApplyAsync(NpgsqlDataSource db)
    {
        await using var command = db.CreateCommand("""
            CREATE TABLE IF NOT EXISTS payment_schema_versions (version INTEGER PRIMARY KEY, applied_at TIMESTAMPTZ NOT NULL DEFAULT now());
            ALTER TABLE payments ADD COLUMN IF NOT EXISTS actor_id BIGINT;
            ALTER TABLE payments ADD COLUMN IF NOT EXISTS currency VARCHAR(3) NOT NULL DEFAULT 'VND';
            ALTER TABLE payments ADD COLUMN IF NOT EXISTS checkout_expires_at TIMESTAMPTZ;
            ALTER TABLE payments ADD COLUMN IF NOT EXISTS checkout_token_hash CHAR(64);
            ALTER TABLE payments ADD COLUMN IF NOT EXISTS stripe_session_id VARCHAR(200);
            ALTER TABLE payments ADD COLUMN IF NOT EXISTS stripe_checkout_url TEXT;
            ALTER TABLE payments DROP CONSTRAINT IF EXISTS payments_status_check;
            ALTER TABLE payments ADD CONSTRAINT payments_status_check CHECK (status IN ('PENDING','SUCCEEDED','FAILED','REFUND_PENDING','REFUNDED'));
            CREATE UNIQUE INDEX IF NOT EXISTS payments_booking_unique ON payments(booking_id);
            CREATE UNIQUE INDEX IF NOT EXISTS payments_checkout_token_unique ON payments(checkout_token_hash) WHERE checkout_token_hash IS NOT NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS payments_stripe_session_unique ON payments(stripe_session_id) WHERE stripe_session_id IS NOT NULL;
            CREATE TABLE IF NOT EXISTS provider_events (
                id UUID PRIMARY KEY, payment_id BIGINT NOT NULL REFERENCES payments(id),
                transaction_ref VARCHAR(200) NOT NULL, status VARCHAR(20) NOT NULL,
                amount NUMERIC(12,2) NOT NULL, currency VARCHAR(3) NOT NULL,
                received_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            CREATE UNIQUE INDEX IF NOT EXISTS provider_transaction_unique ON provider_events(transaction_ref, status);
            ALTER TABLE refunds ADD COLUMN IF NOT EXISTS operation_id UUID;
            CREATE UNIQUE INDEX IF NOT EXISTS refunds_operation_unique ON refunds(operation_id) WHERE operation_id IS NOT NULL;
            INSERT INTO payment_schema_versions(version) VALUES (1) ON CONFLICT DO NOTHING;
            """);
        await command.ExecuteNonQueryAsync();
    }
}
