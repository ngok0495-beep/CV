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
            ALTER TABLE trips ADD COLUMN IF NOT EXISTS version BIGINT NOT NULL DEFAULT 1;
            DO $$ DECLARE definition TEXT; BEGIN
                SELECT pg_get_constraintdef(oid) INTO definition FROM pg_constraint WHERE conname='trips_status_check';
                IF definition IS NOT NULL AND definition NOT LIKE '%BOARDING%' THEN
                    ALTER TABLE trips DROP CONSTRAINT trips_status_check;
                END IF;
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='trips_status_check') THEN
                    ALTER TABLE trips ADD CONSTRAINT trips_status_check
                    CHECK (status IN ('SCHEDULED','BOARDING','DEPARTED','COMPLETED','CANCELLED'));
                END IF;
            END $$;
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
            ALTER TABLE trip_seats ADD COLUMN IF NOT EXISTS booking_id BIGINT;
            DO $$ BEGIN
                IF NOT EXISTS (SELECT 1 FROM trip_schema_versions WHERE version=3) THEN
                    UPDATE trip_seats AS seat SET booking_id = owner.booking_id
                    FROM (SELECT DISTINCT ON (hold.trip_id, item.seat_code) hold.trip_id, item.seat_code, hold.booking_id
                          FROM seat_holds AS hold JOIN seat_hold_items AS item ON item.hold_id = hold.id
                          WHERE hold.status = 'COMMITTED' ORDER BY hold.trip_id, item.seat_code, hold.created_at DESC) AS owner
                    WHERE seat.trip_id = owner.trip_id AND seat.seat_code = owner.seat_code
                      AND seat.status = 'BOOKED' AND seat.booking_id IS NULL;
                    INSERT INTO trip_schema_versions(version) VALUES (3) ON CONFLICT DO NOTHING;
                END IF;
            END $$;
            CREATE INDEX IF NOT EXISTS trip_seats_booking_idx ON trip_seats(booking_id) WHERE booking_id IS NOT NULL;
            CREATE INDEX IF NOT EXISTS seat_holds_expiry_idx ON seat_holds(expires_at) WHERE status='ACTIVE';
            CREATE INDEX IF NOT EXISTS trip_seats_hold_idx ON trip_seats(hold_id) WHERE hold_id IS NOT NULL;
            CREATE INDEX IF NOT EXISTS trips_city_departure_idx ON trips (lower(origin_city), lower(destination_city), departure_time) WHERE status = 'SCHEDULED';
            CREATE INDEX IF NOT EXISTS trips_locations_departure_idx ON trips (departure_time)
                INCLUDE (origin_city, destination_city, bus_id, operator_id)
                WHERE status='SCHEDULED' AND origin_city IS NOT NULL AND destination_city IS NOT NULL;
            CREATE INDEX IF NOT EXISTS trips_snapshot_backfill_idx ON trips(id) WHERE origin_city IS NULL;
            CREATE EXTENSION IF NOT EXISTS btree_gist;
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname='trips_bus_schedule_no_overlap'
                    AND pg_get_constraintdef(oid) NOT LIKE '%BOARDING%') THEN
                    ALTER TABLE trips DROP CONSTRAINT trips_bus_schedule_no_overlap;
                END IF;
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'trips_bus_schedule_no_overlap') THEN
                    ALTER TABLE trips ADD CONSTRAINT trips_bus_schedule_no_overlap
                    EXCLUDE USING gist (bus_id WITH =, tstzrange(departure_time, arrival_time, '[)') WITH &&)
                    WHERE (status IN ('SCHEDULED','BOARDING','DEPARTED'));
                END IF;
            END $$;
            CREATE TABLE IF NOT EXISTS trip_assignment_snapshots (
                trip_id BIGINT PRIMARY KEY REFERENCES trips(id), assignment_id BIGINT NOT NULL,
                driver_id BIGINT NOT NULL, operator_id BIGINT NOT NULL, vehicle_id BIGINT NOT NULL,
                status VARCHAR(20) NOT NULL, event_at TIMESTAMPTZ NOT NULL
            );
            CREATE TABLE IF NOT EXISTS trip_boarding_barriers (
                trip_id BIGINT PRIMARY KEY REFERENCES trips(id), opened_at TIMESTAMPTZ NOT NULL,
                closed_at TIMESTAMPTZ, event_at TIMESTAMPTZ NOT NULL
            );
            CREATE TABLE IF NOT EXISTS trip_driver_actions (
                trip_id BIGINT NOT NULL REFERENCES trips(id), action VARCHAR(20) NOT NULL,
                actor_id BIGINT NOT NULL, recorded_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                PRIMARY KEY(trip_id,action)
            );
            CREATE TABLE IF NOT EXISTS trip_incidents (
                id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY, trip_id BIGINT NOT NULL REFERENCES trips(id),
                actor_id BIGINT NOT NULL, kind VARCHAR(30) NOT NULL, description VARCHAR(1000) NOT NULL,
                idempotency_key UUID NOT NULL UNIQUE, request_hash CHAR(64) NOT NULL,
                reported_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            INSERT INTO trip_schema_versions(version) VALUES (1) ON CONFLICT DO NOTHING;
            INSERT INTO trip_schema_versions(version) VALUES (2) ON CONFLICT DO NOTHING;
            """, connection, transaction);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }
}
