CREATE TABLE tickets (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    booking_id BIGINT NOT NULL,
    booking_item_id BIGINT NOT NULL UNIQUE,
    user_id BIGINT NOT NULL,
    trip_id BIGINT NOT NULL,
    seat_code VARCHAR(20) NOT NULL,
    qr_token_hash CHAR(64) UNIQUE,
    status VARCHAR(20) NOT NULL DEFAULT 'ISSUED' CHECK (status IN ('ISSUED','CHECKED_IN','VOIDED')),
    issued_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX tickets_user_issued_idx ON tickets(user_id,issued_at DESC);
CREATE INDEX tickets_booking_idx ON tickets(booking_id);
