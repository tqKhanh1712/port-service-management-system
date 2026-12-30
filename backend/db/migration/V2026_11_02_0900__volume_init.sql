CREATE SCHEMA IF NOT EXISTS volume;
CREATE TABLE volume.volume_period (
 id uuid PRIMARY KEY, contract_id uuid NOT NULL, customer_id uuid NOT NULL,
 period_from date NOT NULL, period_to date NOT NULL, status text NOT NULL DEFAULT 'OPEN',
 lock_seq int NOT NULL DEFAULT 0, locked_at timestamptz, locked_by uuid,
 reopen_count int NOT NULL DEFAULT 0, last_reopen_reason text, created_by uuid,
 version bigint NOT NULL DEFAULT 0, CONSTRAINT ck_volume_range CHECK(period_from <= period_to)
);
CREATE UNIQUE INDEX uq_volume_period ON volume.volume_period(contract_id,period_from,period_to);
CREATE TABLE volume.volume_record (
 id uuid PRIMARY KEY, period_id uuid NOT NULL REFERENCES volume.volume_period(id),
 service_code text NOT NULL, occurred_on date NOT NULL, quantity numeric(18,3) NOT NULL CHECK(quantity>0),
 uom text NOT NULL, source text NOT NULL, import_batch_id uuid, reference text,
 status text NOT NULL DEFAULT 'CONFIRMED', note text, version bigint NOT NULL DEFAULT 0
);
CREATE UNIQUE INDEX uq_volume_reference ON volume.volume_record(period_id,source,reference) WHERE reference IS NOT NULL;
CREATE TABLE volume.billing_hold (
 id uuid PRIMARY KEY, period_id uuid NOT NULL REFERENCES volume.volume_period(id),
 sheet_id uuid NOT NULL, lock_seq int NOT NULL, acquired_at timestamptz NOT NULL DEFAULT now(), released_at timestamptz
);
