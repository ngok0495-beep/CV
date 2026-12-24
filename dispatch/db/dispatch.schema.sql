CREATE EXTENSION IF NOT EXISTS btree_gist;
CREATE TABLE IF NOT EXISTS trip_assignments (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    trip_id BIGINT NOT NULL CHECK (trip_id > 0),
    operator_id BIGINT NOT NULL CHECK (operator_id > 0),
    vehicle_id BIGINT NOT NULL CHECK (vehicle_id > 0),
    driver_id BIGINT NOT NULL CHECK (driver_id > 0),
    starts_at TIMESTAMPTZ NOT NULL,
    ends_at TIMESTAMPTZ NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'ASSIGNED' CHECK (status IN ('ASSIGNED','ACCEPTED','DECLINED','CANCELLED','COMPLETED')),
    idempotency_key UUID NOT NULL UNIQUE,
    request_hash CHAR(64) NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CHECK (ends_at > starts_at)
);
CREATE UNIQUE INDEX IF NOT EXISTS trip_assignments_active_trip_unique ON trip_assignments(trip_id)
    WHERE status IN ('ASSIGNED','ACCEPTED');
CREATE INDEX IF NOT EXISTS trip_assignments_driver_time_idx ON trip_assignments(driver_id,starts_at DESC);
CREATE TABLE IF NOT EXISTS resource_reservations (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    assignment_id BIGINT NOT NULL REFERENCES trip_assignments(id),
    resource_type VARCHAR(10) NOT NULL CHECK (resource_type IN ('DRIVER','VEHICLE')),
    resource_id BIGINT NOT NULL CHECK (resource_id > 0),
    starts_at TIMESTAMPTZ NOT NULL,
    ends_at TIMESTAMPTZ NOT NULL,
    active BOOLEAN NOT NULL DEFAULT true,
    CHECK (ends_at > starts_at),
    UNIQUE(assignment_id,resource_type)
);
DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='dispatch_resource_no_overlap') THEN
        ALTER TABLE resource_reservations ADD CONSTRAINT dispatch_resource_no_overlap
        EXCLUDE USING gist (resource_type WITH =, resource_id WITH =,
            tstzrange(starts_at,ends_at,'[)') WITH &&) WHERE (active);
    END IF;
END $$;
CREATE TABLE IF NOT EXISTS assignment_history (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    assignment_id BIGINT NOT NULL REFERENCES trip_assignments(id),
    from_status VARCHAR(20),
    to_status VARCHAR(20) NOT NULL,
    actor_id BIGINT NOT NULL,
    recorded_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
