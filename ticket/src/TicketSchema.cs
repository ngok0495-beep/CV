using Npgsql;

public static class TicketSchema
{
    public static async Task ApplyAsync(NpgsqlDataSource db)
    {
        await using var command = db.CreateCommand("""
            CREATE TABLE IF NOT EXISTS tickets (
                id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                booking_id BIGINT NOT NULL, booking_item_id BIGINT NOT NULL UNIQUE,
                user_id BIGINT NOT NULL, trip_id BIGINT NOT NULL,
                seat_code VARCHAR(20) NOT NULL, qr_token_hash CHAR(64) UNIQUE,
                status VARCHAR(20) NOT NULL DEFAULT 'ISSUED'
                    CHECK (status IN ('ISSUED','CHECKED_IN','VOIDED')),
                issued_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            ALTER TABLE tickets ADD COLUMN IF NOT EXISTS booking_verified_at TIMESTAMPTZ;
            CREATE INDEX IF NOT EXISTS tickets_user_issued_idx ON tickets(user_id,issued_at DESC);
            CREATE INDEX IF NOT EXISTS tickets_booking_idx ON tickets(booking_id);
            """);
        await command.ExecuteNonQueryAsync();
    }
}
