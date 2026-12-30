-- Speed up idempotent projection checks for retried outbox events.
CREATE INDEX IF NOT EXISTS ix_audit_source_event
    ON audit.audit_entry ((payload->>'sourceEventId'))
    WHERE payload ? 'sourceEventId';
