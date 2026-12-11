CREATE TABLE IF NOT EXISTS audit_events (
    id UUID PRIMARY KEY,
    source TEXT NOT NULL,
    actor_id BIGINT NOT NULL,
    actor_role TEXT NOT NULL,
    action TEXT NOT NULL,
    resource TEXT NOT NULL,
    target_id BIGINT,
    status_code INTEGER NOT NULL,
    correlation_id UUID NOT NULL,
    occurred_at TIMESTAMPTZ NOT NULL,
    received_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS audit_events_time_idx ON audit_events(occurred_at DESC,id DESC);
CREATE INDEX IF NOT EXISTS audit_events_actor_idx ON audit_events(actor_id,occurred_at DESC);
CREATE INDEX IF NOT EXISTS audit_events_target_idx ON audit_events(target_id,occurred_at DESC) WHERE target_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS audit_events_correlation_idx ON audit_events(correlation_id);
CREATE TABLE IF NOT EXISTS security_events (
    id UUID PRIMARY KEY REFERENCES audit_events(id),
    status_code INTEGER NOT NULL,
    occurred_at TIMESTAMPTZ NOT NULL
);
CREATE OR REPLACE FUNCTION deny_audit_changes() RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION 'Audit records are append-only';
END;
$$ LANGUAGE plpgsql;
DROP TRIGGER IF EXISTS audit_events_immutable ON audit_events;
CREATE TRIGGER audit_events_immutable BEFORE UPDATE OR DELETE ON audit_events
    FOR EACH ROW EXECUTE FUNCTION deny_audit_changes();
DROP TRIGGER IF EXISTS security_events_immutable ON security_events;
CREATE TRIGGER security_events_immutable BEFORE UPDATE OR DELETE ON security_events
    FOR EACH ROW EXECUTE FUNCTION deny_audit_changes();
