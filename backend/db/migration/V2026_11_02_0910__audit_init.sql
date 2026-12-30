CREATE SCHEMA IF NOT EXISTS audit;
CREATE SEQUENCE audit.audit_entry_id_seq;
CREATE TABLE audit.audit_entry (
 id bigint NOT NULL DEFAULT nextval('audit.audit_entry_id_seq'), occurred_at timestamptz NOT NULL,
 kind text NOT NULL, actor_id uuid, actor_name_snapshot text NOT NULL, on_behalf_of uuid,
 entity_type text NOT NULL, entity_id uuid NOT NULL, root_type text NOT NULL, root_id uuid NOT NULL,
 action text NOT NULL, from_status text, to_status text, note text, correlation_id text,
 before jsonb, after jsonb, payload jsonb, prev_hash char(64) NOT NULL, hash char(64) NOT NULL,
 PRIMARY KEY(id,occurred_at)
) PARTITION BY RANGE(occurred_at);
CREATE TABLE audit.audit_entry_default PARTITION OF audit.audit_entry DEFAULT;
CREATE INDEX ix_audit_root ON audit.audit_entry(root_type,root_id,occurred_at);
CREATE TABLE audit.audit_chain_head(id int PRIMARY KEY CHECK(id=1),last_id bigint,last_hash char(64) NOT NULL);
INSERT INTO audit.audit_chain_head VALUES(1,NULL,repeat('0',64));
CREATE OR REPLACE FUNCTION audit.forbid_mutation() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'audit_entry is append-only'; END $$;
CREATE TRIGGER trg_audit_no_update BEFORE UPDATE OR DELETE ON audit.audit_entry FOR EACH ROW EXECUTE FUNCTION audit.forbid_mutation();
