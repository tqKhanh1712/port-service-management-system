-- Add performance indexes for audit timeline queries
-- audit_init only created ix_audit_root; entity/actor/correlation lookups were missing.
CREATE INDEX IF NOT EXISTS ix_audit_entity ON audit.audit_entry (entity_type, entity_id, occurred_at);
CREATE INDEX IF NOT EXISTS ix_audit_actor  ON audit.audit_entry (actor_id, occurred_at);
CREATE INDEX IF NOT EXISTS ix_audit_corr   ON audit.audit_entry (correlation_id);

-- Add monthly partitions for current and upcoming months.
-- audit_init created only audit_entry_default (catch-all); explicit partitions improve query pruning.
CREATE TABLE IF NOT EXISTS audit.audit_entry_2026_11 PARTITION OF audit.audit_entry
    FOR VALUES FROM ('2026-11-01') TO ('2026-12-01');
CREATE TABLE IF NOT EXISTS audit.audit_entry_2026_12 PARTITION OF audit.audit_entry
    FOR VALUES FROM ('2026-12-01') TO ('2027-01-01');
CREATE TABLE IF NOT EXISTS audit.audit_entry_2027_01 PARTITION OF audit.audit_entry
    FOR VALUES FROM ('2027-01-01') TO ('2027-02-01');
