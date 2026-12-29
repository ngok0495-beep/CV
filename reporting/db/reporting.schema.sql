CREATE TABLE IF NOT EXISTS reporting_events (
    id UUID PRIMARY KEY, source TEXT NOT NULL, event_type TEXT NOT NULL,
    aggregate_id BIGINT NOT NULL, occurred_at TIMESTAMPTZ NOT NULL,
    fact JSONB NOT NULL, received_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS reporting_projection_version (
    id SMALLINT PRIMARY KEY CHECK (id=1), version BIGINT NOT NULL DEFAULT 0
);
INSERT INTO reporting_projection_version(id) VALUES (1) ON CONFLICT DO NOTHING;
CREATE INDEX IF NOT EXISTS reporting_events_order_idx ON reporting_events(occurred_at,id);
CREATE TABLE IF NOT EXISTS reporting_cursors (
    source TEXT PRIMARY KEY, occurred_at TIMESTAMPTZ NOT NULL, event_id UUID NOT NULL,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS reporting_bookings (
    booking_id BIGINT PRIMARY KEY, trip_id BIGINT NOT NULL, operator_id BIGINT,
    employee_id BIGINT, amount NUMERIC(14,2) NOT NULL, status TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL, event_at TIMESTAMPTZ NOT NULL, event_id UUID NOT NULL
);
CREATE TABLE IF NOT EXISTS reporting_payments (
    payment_id BIGINT PRIMARY KEY, booking_id BIGINT NOT NULL, amount NUMERIC(14,2) NOT NULL,
    currency TEXT NOT NULL, status TEXT NOT NULL, paid_at TIMESTAMPTZ,
    refunded_amount NUMERIC(14,2) NOT NULL DEFAULT 0,
    event_at TIMESTAMPTZ NOT NULL, event_id UUID NOT NULL
);
ALTER TABLE reporting_payments ADD COLUMN IF NOT EXISTS refunded_amount NUMERIC(14,2) NOT NULL DEFAULT 0;
CREATE TABLE IF NOT EXISTS reporting_tickets (
    ticket_id BIGINT PRIMARY KEY, booking_id BIGINT, trip_id BIGINT NOT NULL,
    issued_at TIMESTAMPTZ, checkin_at TIMESTAMPTZ, shift_id BIGINT,
    employee_id BIGINT, operator_id BIGINT
);
CREATE TABLE IF NOT EXISTS reporting_shifts (
    shift_id BIGINT PRIMARY KEY, employee_id BIGINT NOT NULL, operator_id BIGINT NOT NULL,
    clock_in_at TIMESTAMPTZ, clock_out_at TIMESTAMPTZ
);
