-- Fix: add missing audit columns on volume.volume_period
-- Original init had created_by but was missing created_at, updated_at, updated_by.
ALTER TABLE volume.volume_period
    ADD COLUMN IF NOT EXISTS created_at timestamptz NOT NULL DEFAULT now(),
    ADD COLUMN IF NOT EXISTS updated_at timestamptz,
    ADD COLUMN IF NOT EXISTS updated_by uuid;

-- Fix: add missing audit columns on volume.volume_record
-- Original init had none of the four audit columns.
ALTER TABLE volume.volume_record
    ADD COLUMN IF NOT EXISTS created_at timestamptz NOT NULL DEFAULT now(),
    ADD COLUMN IF NOT EXISTS created_by uuid,
    ADD COLUMN IF NOT EXISTS updated_at timestamptz,
    ADD COLUMN IF NOT EXISTS updated_by uuid;

-- Performance indexes for volume_period
CREATE INDEX IF NOT EXISTS ix_vp_status   ON volume.volume_period (status, period_to);
CREATE INDEX IF NOT EXISTS ix_vp_customer ON volume.volume_period (customer_id, period_from DESC);

-- Performance indexes for volume_record
CREATE INDEX IF NOT EXISTS ix_vr_agg     ON volume.volume_record (period_id, service_code, occurred_on) INCLUDE (quantity);
CREATE INDEX IF NOT EXISTS ix_vr_pending ON volume.volume_record (period_id) WHERE status = 'PENDING_RECONCILE';
