-- Billing: bảng gốc và dòng phí cho Sprint 1.
CREATE SCHEMA IF NOT EXISTS billing;

CREATE TABLE billing.payment_sheet (
    id uuid PRIMARY KEY,
    number text NOT NULL UNIQUE,
    kind text NOT NULL CHECK (kind IN ('ORIGINAL','ADJUSTMENT')),
    adjustment_effect text CHECK (adjustment_effect IN ('CREDIT','DEBIT')),
    adjusts_sheet_id uuid REFERENCES billing.payment_sheet(id),
    contract_id uuid NOT NULL,
    customer_id uuid NOT NULL,
    period_id uuid NOT NULL,
    period_from date NOT NULL,
    period_to date NOT NULL,
    volume_lock_seq integer NOT NULL CHECK (volume_lock_seq >= 0),
    currency text NOT NULL CHECK (currency IN ('VND','USD')),
    status text NOT NULL CHECK (status IN ('CALCULATED','RECONCILED','SUBMITTED','UNDER_REVIEW','APPROVED','REVISION','REJECTED','SIGNING','SIGNED','ISSUED')),
    subtotal numeric(20,2) NOT NULL DEFAULT 0,
    tax_total numeric(20,2) NOT NULL DEFAULT 0,
    grand_total numeric(20,2) NOT NULL DEFAULT 0,
    workflow_instance_id uuid,
    signing_session_id uuid,
    signed_file_id uuid,
    reconciled_by uuid,
    reconciled_at timestamptz,
    issued_by uuid,
    issued_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT now(),
    created_by uuid NOT NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    updated_by uuid NOT NULL,
    version bigint NOT NULL DEFAULT 0,
    CONSTRAINT ck_billing_period CHECK (period_from <= period_to),
    CONSTRAINT ck_billing_amount CHECK (subtotal >= 0 AND tax_total >= 0 AND grand_total = subtotal + tax_total),
    CONSTRAINT ck_billing_adjustment CHECK (
      (kind = 'ORIGINAL' AND adjustment_effect IS NULL AND adjusts_sheet_id IS NULL)
      OR (kind = 'ADJUSTMENT' AND adjustment_effect IS NOT NULL AND adjusts_sheet_id IS NOT NULL AND adjusts_sheet_id <> id))
);
CREATE UNIQUE INDEX uq_billing_original_period ON billing.payment_sheet(contract_id,period_id)
  WHERE kind = 'ORIGINAL' AND status <> 'REJECTED';
CREATE INDEX ix_billing_sheet_contract ON billing.payment_sheet(contract_id,period_from DESC);
CREATE INDEX ix_billing_sheet_status ON billing.payment_sheet(status,updated_at DESC);
CREATE INDEX ix_billing_adjusts ON billing.payment_sheet(adjusts_sheet_id) WHERE adjusts_sheet_id IS NOT NULL;

CREATE TABLE billing.payment_sheet_line (
    id uuid PRIMARY KEY,
    sheet_id uuid NOT NULL REFERENCES billing.payment_sheet(id),
    line_no integer NOT NULL CHECK (line_no > 0),
    service_code text NOT NULL,
    service_name_snapshot text NOT NULL,
    uom_snapshot text NOT NULL,
    segment_from date NOT NULL,
    segment_to date NOT NULL,
    actual_quantity numeric(20,3) NOT NULL CHECK (actual_quantity >= 0),
    billed_quantity numeric(20,3) NOT NULL CHECK (billed_quantity >= 0),
    unit_price_snapshot numeric(20,2) NOT NULL CHECK (unit_price_snapshot >= 0),
    price_list_id uuid,
    price_list_version integer,
    auto_amount numeric(20,2) NOT NULL CHECK (auto_amount >= 0),
    manual_delta numeric(20,2) NOT NULL DEFAULT 0,
    manual_reason text,
    amount numeric(20,2) NOT NULL CHECK (amount >= 0),
    tax_rate_snapshot numeric(7,5) NOT NULL CHECK (tax_rate_snapshot >= 0 AND tax_rate_snapshot < 1),
    tax_amount numeric(20,2) NOT NULL CHECK (tax_amount >= 0),
    mandatory boolean NOT NULL DEFAULT false,
    adjusts_line_id uuid REFERENCES billing.payment_sheet_line(id),
    CONSTRAINT uq_billing_line_no UNIQUE(sheet_id,line_no),
    CONSTRAINT ck_billing_line_dates CHECK (segment_from <= segment_to),
    CONSTRAINT ck_billing_line_amount CHECK (amount = auto_amount + manual_delta),
    CONSTRAINT ck_billing_line_reason CHECK (manual_delta = 0 OR length(trim(coalesce(manual_reason,''))) >= 10),
    CONSTRAINT ck_billing_line_source CHECK (price_list_id IS NOT NULL OR adjusts_line_id IS NOT NULL)
);
CREATE INDEX ix_billing_line_sheet ON billing.payment_sheet_line(sheet_id);

CREATE TABLE billing.sheet_number_counter (
    kind text NOT NULL CHECK (kind IN ('ORIGINAL','ADJUSTMENT')),
    year_month char(6) NOT NULL,
    last_seq bigint NOT NULL DEFAULT 0 CHECK (last_seq >= 0),
    PRIMARY KEY(kind,year_month)
);
