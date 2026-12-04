CREATE TABLE bookings (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    user_id BIGINT NOT NULL,
    trip_id BIGINT NOT NULL,
    total_amount NUMERIC(12,2) NOT NULL CHECK (total_amount >= 0),
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    hold_expires_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    hold_id UUID,
    hold_operation_id UUID,
    version BIGINT NOT NULL DEFAULT 1,
    last_error TEXT,
    payment_id BIGINT,
    CONSTRAINT bookings_status_check CHECK (status IN ('PENDING', 'PENDING_HOLD', 'AWAITING_PAYMENT', 'CONFIRMED', 'CANCELLED', 'EXPIRED', 'REFUND_PENDING', 'REFUNDED')),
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
CREATE TABLE booking_saga_states (
    booking_id BIGINT PRIMARY KEY REFERENCES bookings(id),
    operation_id UUID NOT NULL UNIQUE,
    request_payload JSONB NOT NULL,
    state VARCHAR(30) NOT NULL,
    attempts INTEGER NOT NULL DEFAULT 0,
    next_retry_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    last_error TEXT,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE TABLE idempotency_keys (
    actor_id BIGINT NOT NULL,
    operation VARCHAR(80) NOT NULL,
    key_hash CHAR(64) NOT NULL,
    request_hash CHAR(64) NOT NULL,
    booking_id BIGINT NOT NULL REFERENCES bookings(id),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    expires_at TIMESTAMPTZ NOT NULL DEFAULT now() + interval '24 hours',
    PRIMARY KEY(actor_id, operation, key_hash)
);
CREATE TABLE booking_payment_events (
    event_id UUID PRIMARY KEY, booking_id BIGINT NOT NULL, payment_id BIGINT NOT NULL,
    status VARCHAR(20) NOT NULL, amount NUMERIC(12,2) NOT NULL,
    currency VARCHAR(3) NOT NULL, processed_at TIMESTAMPTZ,
    attempts INTEGER NOT NULL DEFAULT 0, next_retry_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    last_error TEXT, received_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX booking_payment_pending_idx ON booking_payment_events(next_retry_at) WHERE processed_at IS NULL;
