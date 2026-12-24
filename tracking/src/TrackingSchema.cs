using Npgsql;

public static class TrackingSchema
{
    public static async Task ApplyAsync(NpgsqlDataSource db)
    {
        await using var command = db.CreateCommand("""
            CREATE TABLE IF NOT EXISTS tracking_sessions (
              trip_id BIGINT PRIMARY KEY, route_id BIGINT NOT NULL, operator_id BIGINT NOT NULL,
              status TEXT NOT NULL CHECK (status IN ('ACTIVE','PAUSED','ENDED')),
              current_sequence INTEGER NOT NULL DEFAULT 0, progress_percent NUMERIC(5,2) NOT NULL DEFAULT 0,
              waypoint_count INTEGER NOT NULL DEFAULT 6,
              version BIGINT NOT NULL DEFAULT 1, next_tick_at TIMESTAMPTZ,
              updated_at TIMESTAMPTZ NOT NULL DEFAULT now(), ended_at TIMESTAMPTZ,
              route_distance_meters INTEGER NOT NULL DEFAULT 0, route_source TEXT NOT NULL DEFAULT 'DEMO_FIXED'
            );
            ALTER TABLE tracking_sessions ADD COLUMN IF NOT EXISTS route_distance_meters INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE tracking_sessions ADD COLUMN IF NOT EXISTS route_source TEXT NOT NULL DEFAULT 'DEMO_FIXED';
            ALTER TABLE tracking_sessions ADD COLUMN IF NOT EXISTS waypoint_count INTEGER NOT NULL DEFAULT 6;
            CREATE TABLE IF NOT EXISTS route_waypoints (
              trip_id BIGINT NOT NULL REFERENCES tracking_sessions(trip_id), sequence INTEGER NOT NULL,
              latitude DOUBLE PRECISION NOT NULL CHECK(latitude BETWEEN -90 AND 90),
              longitude DOUBLE PRECISION NOT NULL CHECK(longitude BETWEEN -180 AND 180),
              PRIMARY KEY(trip_id,sequence)
            );
            CREATE TABLE IF NOT EXISTS vehicle_locations (
              trip_id BIGINT NOT NULL REFERENCES tracking_sessions(trip_id), sequence INTEGER NOT NULL,
              latitude DOUBLE PRECISION NOT NULL, longitude DOUBLE PRECISION NOT NULL,
              simulated_at TIMESTAMPTZ NOT NULL DEFAULT now(), PRIMARY KEY(trip_id,sequence)
            );
            CREATE TABLE IF NOT EXISTS tracking_actions (
              id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY, trip_id BIGINT NOT NULL,
              actor_id BIGINT NOT NULL, actor_role TEXT NOT NULL DEFAULT 'ADMIN', action TEXT NOT NULL,
              created_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            ALTER TABLE tracking_actions ADD COLUMN IF NOT EXISTS actor_role TEXT NOT NULL DEFAULT 'ADMIN';
            CREATE INDEX IF NOT EXISTS vehicle_locations_time_idx ON vehicle_locations(simulated_at);
            """);
        await command.ExecuteNonQueryAsync();
    }
}
