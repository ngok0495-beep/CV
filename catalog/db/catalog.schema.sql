CREATE TABLE operators (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name VARCHAR(200) NOT NULL,
    phone VARCHAR(30),
    status VARCHAR(20) NOT NULL DEFAULT 'ACTIVE',
    CONSTRAINT operators_status_check CHECK (status IN ('ACTIVE', 'INACTIVE'))
);

CREATE TABLE stations (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name VARCHAR(200) NOT NULL,
    city VARCHAR(120) NOT NULL,
    address TEXT NOT NULL
);

CREATE TABLE routes (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    origin_station_id BIGINT NOT NULL REFERENCES stations(id),
    destination_station_id BIGINT NOT NULL REFERENCES stations(id),
    distance_km NUMERIC(9,2) NOT NULL CHECK (distance_km > 0),
    duration_min INTEGER NOT NULL CHECK (duration_min > 0),
    version BIGINT NOT NULL DEFAULT 1,
    is_active BOOLEAN NOT NULL DEFAULT true,
    CONSTRAINT routes_distinct_stations CHECK (origin_station_id <> destination_station_id),
    CONSTRAINT routes_station_pair_unique UNIQUE (origin_station_id, destination_station_id)
);

CREATE TABLE buses (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    operator_id BIGINT NOT NULL REFERENCES operators(id),
    plate_number VARCHAR(30) NOT NULL UNIQUE,
    bus_type VARCHAR(80) NOT NULL,
    total_seats INTEGER NOT NULL CHECK (total_seats > 0),
    version BIGINT NOT NULL DEFAULT 1
);

CREATE TABLE seat_templates (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    bus_id BIGINT NOT NULL REFERENCES buses(id) ON DELETE CASCADE,
    seat_code VARCHAR(20) NOT NULL,
    floor SMALLINT NOT NULL CHECK (floor > 0),
    row_no SMALLINT NOT NULL CHECK (row_no > 0),
    col_no SMALLINT NOT NULL CHECK (col_no > 0),
    CONSTRAINT seat_templates_bus_code_unique UNIQUE (bus_id, seat_code),
    CONSTRAINT seat_templates_bus_position_unique UNIQUE (bus_id, floor, row_no, col_no)
);

CREATE INDEX buses_operator_idx ON buses (operator_id);
