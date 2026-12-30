-- Temporary F06 input for local Billing demo. Replace this read model when F06 is implemented.
CREATE TABLE billing.demo_period (
    id uuid PRIMARY KEY,
    contract_id uuid NOT NULL,
    period_from date NOT NULL,
    period_to date NOT NULL,
    status text NOT NULL CHECK (status IN ('LOCKED')),
    lock_seq int NOT NULL CHECK (lock_seq > 0),
    UNIQUE (contract_id, period_from, period_to)
);

CREATE TABLE billing.demo_volume (
    id uuid PRIMARY KEY,
    period_id uuid NOT NULL REFERENCES billing.demo_period(id),
    service_code text NOT NULL,
    segment_from date NOT NULL,
    segment_to date NOT NULL,
    quantity numeric(20,3) NOT NULL CHECK (quantity >= 0),
    UNIQUE (period_id, service_code, segment_from, segment_to)
);
