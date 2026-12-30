-- No historical backfill: NULL sequence marks legacy terms requiring verified reconciliation.
ALTER TABLE contract.contract_terms ADD COLUMN apply_sequence bigint;
CREATE UNIQUE INDEX uq_contract_terms_sequence ON contract.contract_terms(contract_id, apply_sequence);
CREATE INDEX ix_contract_terms_order ON contract.contract_terms(contract_id, valid_from DESC, apply_sequence DESC);
CREATE UNIQUE INDEX uq_addendum_date_type ON contract.addendum(contract_id,effective_from,type)
 WHERE status IN ('SUBMITTED','UNDER_REVIEW','REVISION_REQUESTED','APPROVED','APPLIED');
ALTER TABLE contract.contract ADD COLUMN signed_at timestamptz,
 ADD COLUMN cancelled_at timestamptz, ADD COLUMN cancelled_on date;
ALTER TABLE contract.addendum ADD COLUMN submit_config_snapshot jsonb;
CREATE TABLE contract.contract_active_period (
 id uuid PRIMARY KEY, contract_id uuid NOT NULL REFERENCES contract.contract(id),
 valid_from date NOT NULL, valid_to date NOT NULL,
 reason text NOT NULL, source_addendum_id uuid REFERENCES contract.addendum(id),
 recorded_at timestamptz NOT NULL,
 CONSTRAINT ck_active_period_dates CHECK(valid_from <= valid_to)
);
-- Inclusive ranges; exclusion protects against overlapping periods under any writer.
CREATE EXTENSION IF NOT EXISTS btree_gist;
ALTER TABLE contract.contract_active_period ADD CONSTRAINT ex_active_period_overlap
 EXCLUDE USING gist(contract_id WITH =, daterange(valid_from,valid_to,'[]') WITH &&);
CREATE TABLE contract.document_signing_binding (
 session_id uuid PRIMARY KEY, -- logical reference, no FK into F08
 approved_document_id uuid NOT NULL REFERENCES contract.approved_document(id),
 bound_at timestamptz NOT NULL
);
CREATE INDEX ix_signing_binding_artifact ON contract.document_signing_binding(approved_document_id);
