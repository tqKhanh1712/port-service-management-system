-- F02: immutable customer history, captured in the same transaction as the aggregate and outbox.
CREATE TABLE customer.history (
    id uuid PRIMARY KEY,
    customer_id uuid NOT NULL REFERENCES customer.customer(id),
    action text NOT NULL CHECK (action IN ('CREATED', 'UPDATED', 'SUSPENDED', 'REACTIVATED')),
    occurred_at timestamptz NOT NULL,
    actor_id uuid NOT NULL,
    actor_name text NOT NULL,
    correlation_id text NOT NULL,
    reason text,
    before_snapshot jsonb,
    after_snapshot jsonb NOT NULL,
    changed_fields text[] NOT NULL
);
CREATE INDEX ix_customer_history ON customer.history(customer_id, occurred_at DESC, id DESC);

CREATE FUNCTION customer.reject_history_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Customer history is append-only' USING ERRCODE = '23514';
END;
$$;
CREATE TRIGGER customer_history_immutable BEFORE UPDATE OR DELETE ON customer.history
    FOR EACH ROW EXECUTE FUNCTION customer.reject_history_mutation();
CREATE TRIGGER customer_history_no_truncate BEFORE TRUNCATE ON customer.history
    FOR EACH STATEMENT EXECUTE FUNCTION customer.reject_history_mutation();

CREATE INDEX ix_customer_code_trgm ON customer.customer USING gin (code gin_trgm_ops);
CREATE INDEX ix_customer_tax_code_trgm ON customer.customer USING gin (tax_code gin_trgm_ops);
CREATE INDEX ix_customer_created ON customer.customer(created_at DESC, id DESC);
CREATE INDEX ix_customer_dept_created ON customer.customer(owner_department_id, created_at DESC, id DESC);
CREATE INDEX ix_customer_status_created ON customer.customer(status, created_at DESC, id DESC);
ALTER TABLE customer.customer ADD CONSTRAINT ck_customer_reason_length
    CHECK (status <> 'SUSPENDED' OR length(trim(status_reason)) BETWEEN 10 AND 2000) NOT VALID;
ALTER TABLE customer.customer VALIDATE CONSTRAINT ck_customer_reason_length;

-- ReadAll is explicit, while existing ALL/DEPARTMENT role scopes remain authoritative for writes.
UPDATE identity.role SET permissions = array_append(permissions, 'Customer.Read')
WHERE code IN ('LEGAL', 'OPERATIONS', 'OPERATIONS_LEAD') AND NOT ('Customer.Read' = ANY(permissions));
UPDATE identity.role SET permissions = array_append(permissions, 'Customer.ReadAll')
WHERE data_scope = 'ALL' AND 'Customer.Read' = ANY(permissions)
    AND NOT ('Customer.ReadAll' = ANY(permissions));
