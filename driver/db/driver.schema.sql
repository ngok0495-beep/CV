CREATE EXTENSION IF NOT EXISTS btree_gist;
CREATE TABLE IF NOT EXISTS auth_account_states (
    account_id BIGINT PRIMARY KEY, active BOOLEAN NOT NULL, event_at TIMESTAMPTZ NOT NULL
);
CREATE TABLE IF NOT EXISTS drivers (
    id BIGINT PRIMARY KEY,
    email VARCHAR(320) NOT NULL,
    operator_id BIGINT CHECK (operator_id > 0),
    full_name VARCHAR(200),
    phone VARCHAR(30),
    auth_active BOOLEAN NOT NULL DEFAULT true,
    auth_event_at TIMESTAMPTZ NOT NULL DEFAULT to_timestamp(0),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS drivers_operator_idx ON drivers(operator_id);
CREATE TABLE IF NOT EXISTS driving_licenses (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    driver_id BIGINT NOT NULL REFERENCES drivers(id),
    license_number VARCHAR(80) NOT NULL UNIQUE,
    license_class VARCHAR(20) NOT NULL,
    expires_on DATE NOT NULL,
    verified_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE(driver_id,license_number)
);
CREATE INDEX IF NOT EXISTS driving_licenses_valid_idx ON driving_licenses(driver_id,expires_on DESC);
CREATE TABLE IF NOT EXISTS driver_availabilities (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    driver_id BIGINT NOT NULL REFERENCES drivers(id),
    starts_at TIMESTAMPTZ NOT NULL,
    ends_at TIMESTAMPTZ NOT NULL,
    kind VARCHAR(20) NOT NULL CHECK (kind IN ('AVAILABLE','UNAVAILABLE')),
    CHECK (ends_at > starts_at)
);
DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='driver_unavailability_no_overlap') THEN
        ALTER TABLE driver_availabilities ADD CONSTRAINT driver_unavailability_no_overlap
        EXCLUDE USING gist (driver_id WITH =, tstzrange(starts_at,ends_at,'[)') WITH &&)
        WHERE (kind='UNAVAILABLE');
    END IF;
END $$;
