CREATE TABLE trips (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    route_id BIGINT NOT NULL,
    bus_id BIGINT NOT NULL,
    departure_time TIMESTAMPTZ NOT NULL,
    arrival_time TIMESTAMPTZ NOT NULL,
    base_price NUMERIC(12,2) NOT NULL CHECK (base_price >= 0),
    status VARCHAR(20) NOT NULL DEFAULT 'SCHEDULED',
    origin_station_id BIGINT,
    destination_station_id BIGINT,
    origin_city VARCHAR(120),
    destination_city VARCHAR(120),
    distance_km NUMERIC(9,2),
    duration_min INTEGER,
    route_version BIGINT,
    operator_id BIGINT,
    bus_plate VARCHAR(30),
    bus_version BIGINT,
    snapshot_at TIMESTAMPTZ,
    snapshot_backfill_attempted_at TIMESTAMPTZ,
    CONSTRAINT trips_time_check CHECK (arrival_time > departure_time),
    CONSTRAINT trips_status_check CHECK (status IN ('SCHEDULED', 'CANCELLED', 'COMPLETED'))
);

CREATE TABLE trip_seats (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    trip_id BIGINT NOT NULL REFERENCES trips(id) ON DELETE CASCADE,
    seat_code VARCHAR(20) NOT NULL,
    price NUMERIC(12,2) NOT NULL CHECK (price >= 0),
    status VARCHAR(20) NOT NULL DEFAULT 'AVAILABLE',
    CONSTRAINT trip_seats_status_check CHECK (status IN ('AVAILABLE', 'HELD', 'BOOKED')),
    CONSTRAINT trip_seats_trip_code_unique UNIQUE (trip_id, seat_code)
);

CREATE TABLE seat_holds (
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
CREATE TABLE seat_hold_items (
    hold_id UUID NOT NULL REFERENCES seat_holds(id),
    seat_code VARCHAR(20) NOT NULL,
    price_vnd BIGINT NOT NULL CHECK (price_vnd >= 0),
    PRIMARY KEY (hold_id, seat_code)
);
ALTER TABLE trip_seats ADD COLUMN hold_id UUID REFERENCES seat_holds(id);
CREATE INDEX seat_holds_expiry_idx ON seat_holds(expires_at) WHERE status='ACTIVE';
CREATE INDEX trip_seats_hold_idx ON trip_seats(hold_id) WHERE hold_id IS NOT NULL;

CREATE INDEX trips_route_departure_idx ON trips (route_id, departure_time);
CREATE INDEX trips_bus_departure_idx ON trips (bus_id, departure_time);
CREATE EXTENSION IF NOT EXISTS btree_gist;
ALTER TABLE trips ADD CONSTRAINT trips_bus_schedule_no_overlap
    EXCLUDE USING gist (bus_id WITH =, tstzrange(departure_time, arrival_time, '[)') WITH &&)
    WHERE (status = 'SCHEDULED');
CREATE INDEX trip_seats_trip_status_idx ON trip_seats (trip_id, status);
CREATE INDEX trips_city_departure_idx ON trips (lower(origin_city), lower(destination_city), departure_time) WHERE status = 'SCHEDULED';
CREATE INDEX trips_locations_departure_idx ON trips (departure_time)
    INCLUDE (origin_city, destination_city, bus_id, operator_id)
    WHERE status='SCHEDULED' AND origin_city IS NOT NULL AND destination_city IS NOT NULL;
