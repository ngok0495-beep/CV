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
            ALTER TABLE tickets ADD COLUMN IF NOT EXISTS passenger_name VARCHAR(200);
            ALTER TABLE tickets ALTER COLUMN passenger_name TYPE VARCHAR(200);
            CREATE TABLE IF NOT EXISTS refunded_bookings (
                booking_id BIGINT PRIMARY KEY, received_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            CREATE TABLE IF NOT EXISTS boarding_sessions (
                trip_id BIGINT PRIMARY KEY, status VARCHAR(10) NOT NULL CHECK (status IN ('OPEN','CLOSED')),
                opened_at TIMESTAMPTZ NOT NULL, closed_at TIMESTAMPTZ
            );
            CREATE TABLE IF NOT EXISTS checkin_records (
                ticket_id BIGINT PRIMARY KEY REFERENCES tickets(id),
                trip_id BIGINT NOT NULL, employee_id BIGINT NOT NULL, operator_id BIGINT NOT NULL,
                shift_id BIGINT NOT NULL, idempotency_key UUID NOT NULL UNIQUE,
                checked_in_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS checkin_records_shift_idx ON checkin_records(shift_id,checked_in_at);
            CREATE INDEX IF NOT EXISTS tickets_user_issued_idx ON tickets(user_id,issued_at DESC);
            CREATE INDEX IF NOT EXISTS tickets_booking_idx ON tickets(booking_id);
            """);
        await command.ExecuteNonQueryAsync();
    }
}
