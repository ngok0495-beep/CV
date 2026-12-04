using Npgsql;

public static class TripSchema
{
    public static async Task ApplyAsync(NpgsqlDataSource source)
    {
        await using var connection = await source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS trip_schema_versions (
                version INTEGER PRIMARY KEY, applied_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS origin_station_id BIGINT;
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS destination_station_id BIGINT;
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS origin_city VARCHAR(120);
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS destination_city VARCHAR(120);
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS distance_km NUMERIC(9,2);
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS duration_min INTEGER;
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS route_version BIGINT;
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS operator_id BIGINT;
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS bus_plate VARCHAR(30);
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS bus_version BIGINT;
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS snapshot_at TIMESTAMPTZ;
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS snapshot_backfill_attempted_at TIMESTAMPTZ;
            CREATE TABLE IF NOT EXISTS seat_holds (
                id UUID PRIMARY KEY,
                operation_id UUID NOT NULL UNIQUE,
                booking_id BIGINT NOT NULL UNIQUE,
                trip_id BIGINT NOT NULL REFERENCES trips(id),
                request_hash CHAR(64) NOT NULL,
                status VARCHAR(20) NOT NULL CHECK (status IN ('ACTIVE','RELEASED','EXPIRED','COMMITTED')),
                total_vnd BIGINT NOT NULL CHECK (total_vnd >= 0),
                expires_at TIMESTAMPTZ NOT NULL,
                created_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            CREATE TABLE IF NOT EXISTS seat_hold_items (
                hold_id UUID NOT NULL REFERENCES seat_holds(id),
                seat_code VARCHAR(20) NOT NULL,
                price_vnd BIGINT NOT NULL CHECK (price_vnd >= 0),
                PRIMARY KEY (hold_id, seat_code)
            );
            ALTER TABLE trip_seats ADD COLUMN IF NOT EXISTS hold_id UUID REFERENCES seat_holds(id);
            CREATE INDEX IF NOT EXISTS seat_holds_expiry_idx ON seat_holds(expires_at) WHERE status='ACTIVE';
            CREATE INDEX IF NOT EXISTS trip_seats_hold_idx ON trip_seats(hold_id) WHERE hold_id IS NOT NULL;
            CREATE INDEX IF NOT EXISTS trips_city_departure_idx ON trips (lower(origin_city), lower(destination_city), departure_time) WHERE status = 'SCHEDULED';
            CREATE EXTENSION IF NOT EXISTS btree_gist;
            DO $$ BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'trips_bus_schedule_no_overlap') THEN
                    ALTER TABLE trips ADD CONSTRAINT trips_bus_schedule_no_overlap
                    EXCLUDE USING gist (bus_id WITH =, tstzrange(departure_time, arrival_time, '[)') WITH &&)
                    WHERE (status = 'SCHEDULED');
                END IF;
            END $$;
            INSERT INTO trip_schema_versions(version) VALUES (1) ON CONFLICT DO NOTHING;
            """, connection, transaction);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }
}
