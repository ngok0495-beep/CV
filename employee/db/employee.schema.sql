CREATE EXTENSION IF NOT EXISTS btree_gist;
CREATE TABLE IF NOT EXISTS auth_account_states (
    account_id BIGINT PRIMARY KEY, active BOOLEAN NOT NULL, event_at TIMESTAMPTZ NOT NULL
);
CREATE TABLE IF NOT EXISTS employees (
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
CREATE INDEX IF NOT EXISTS employees_operator_idx ON employees(operator_id);
CREATE TABLE IF NOT EXISTS shifts (
    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    employee_id BIGINT NOT NULL REFERENCES employees(id),
    operator_id BIGINT NOT NULL CHECK (operator_id > 0),
    starts_at TIMESTAMPTZ NOT NULL,
    ends_at TIMESTAMPTZ NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'PLANNED'
        CHECK (status IN ('PLANNED','CANCELLED','ACTIVE','COMPLETED')),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CHECK (ends_at > starts_at)
);
DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='employee_shifts_no_overlap') THEN
        ALTER TABLE shifts ADD CONSTRAINT employee_shifts_no_overlap
        EXCLUDE USING gist (employee_id WITH =, tstzrange(starts_at,ends_at,'[)') WITH &&)
        WHERE (status IN ('PLANNED','ACTIVE'));
    END IF;
END $$;
CREATE INDEX IF NOT EXISTS shifts_operator_time_idx ON shifts(operator_id,starts_at);
CREATE TABLE IF NOT EXISTS attendances (
    shift_id BIGINT PRIMARY KEY REFERENCES shifts(id),
    employee_id BIGINT NOT NULL REFERENCES employees(id),
    operator_id BIGINT NOT NULL,
    clock_in_at TIMESTAMPTZ NOT NULL,
    clock_out_at TIMESTAMPTZ,
    CHECK (clock_out_at IS NULL OR clock_out_at >= clock_in_at)
);
CREATE INDEX IF NOT EXISTS attendances_employee_open_idx ON attendances(employee_id) WHERE clock_out_at IS NULL;
