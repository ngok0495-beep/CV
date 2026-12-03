CREATE TABLE bookings (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    user_id BIGINT NOT NULL,
    trip_id BIGINT NOT NULL,
    total_amount NUMERIC(12,2) NOT NULL CHECK (total_amount >= 0),
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    hold_expires_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT bookings_status_check CHECK (status IN ('PENDING', 'CONFIRMED', 'CANCELLED', 'EXPIRED')),
    CONSTRAINT bookings_pending_expiry_check CHECK (status <> 'PENDING' OR hold_expires_at IS NOT NULL)
);

CREATE TABLE booking_items (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    booking_id BIGINT NOT NULL REFERENCES bookings(id) ON DELETE CASCADE,
    seat_code VARCHAR(20) NOT NULL,
    price NUMERIC(12,2) NOT NULL CHECK (price >= 0),
    passenger_name VARCHAR(200) NOT NULL,
    passenger_phone VARCHAR(30) NOT NULL,
    CONSTRAINT booking_items_booking_seat_unique UNIQUE (booking_id, seat_code)
);

CREATE INDEX bookings_user_created_idx ON bookings (user_id, created_at DESC);
CREATE INDEX bookings_trip_idx ON bookings (trip_id);
CREATE INDEX bookings_pending_expiry_idx ON bookings (hold_expires_at) WHERE status = 'PENDING';
