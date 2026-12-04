CREATE TABLE payments (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    booking_id BIGINT NOT NULL,
    actor_id BIGINT,
    amount NUMERIC(12,2) NOT NULL CHECK (amount > 0),
    currency VARCHAR(3) NOT NULL DEFAULT 'VND',
    method VARCHAR(50) NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    transaction_ref VARCHAR(200),
    paid_at TIMESTAMPTZ,
    checkout_expires_at TIMESTAMPTZ,
    checkout_token_hash CHAR(64),
    CONSTRAINT payments_status_check CHECK (status IN ('PENDING', 'SUCCEEDED', 'FAILED', 'REFUND_PENDING', 'REFUNDED')),
    CONSTRAINT payments_paid_at_check CHECK (status <> 'SUCCEEDED' OR paid_at IS NOT NULL)
);

CREATE TABLE refunds (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    payment_id BIGINT NOT NULL REFERENCES payments(id),
    amount NUMERIC(12,2) NOT NULL CHECK (amount > 0),
    reason TEXT NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    operation_id UUID,
    CONSTRAINT refunds_status_check CHECK (status IN ('PENDING', 'SUCCEEDED', 'FAILED'))
);

CREATE INDEX payments_booking_idx ON payments (booking_id);
CREATE UNIQUE INDEX payments_transaction_ref_unique ON payments (transaction_ref) WHERE transaction_ref IS NOT NULL;
CREATE UNIQUE INDEX payments_booking_unique ON payments (booking_id);
CREATE UNIQUE INDEX payments_checkout_token_unique ON payments (checkout_token_hash) WHERE checkout_token_hash IS NOT NULL;
CREATE INDEX refunds_payment_idx ON refunds (payment_id);
CREATE UNIQUE INDEX refunds_operation_unique ON refunds (operation_id) WHERE operation_id IS NOT NULL;
CREATE TABLE provider_events (
    id UUID PRIMARY KEY,
    payment_id BIGINT NOT NULL REFERENCES payments(id),
    transaction_ref VARCHAR(200) NOT NULL,
    status VARCHAR(20) NOT NULL,
    amount NUMERIC(12,2) NOT NULL,
    currency VARCHAR(3) NOT NULL,
    received_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX provider_transaction_unique ON provider_events (transaction_ref, status);
