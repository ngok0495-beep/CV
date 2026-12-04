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
