-- Migration: Hỗ trợ ghi nhận sản lượng 2 bước liên kết (Yêu cầu KH -> Thực tế thực hiện) và lưu thông tin đối soát
ALTER TABLE volume.volume_record
    ADD COLUMN IF NOT EXISTS record_kind text NOT NULL DEFAULT 'ACTUAL',
    ADD COLUMN IF NOT EXISTS parent_record_id uuid REFERENCES volume.volume_record(id),
    ADD COLUMN IF NOT EXISTS created_by_name text,
    ADD COLUMN IF NOT EXISTS reconciled_by uuid,
    ADD COLUMN IF NOT EXISTS reconciled_by_name text,
    ADD COLUMN IF NOT EXISTS reconciled_at timestamptz,
    ADD COLUMN IF NOT EXISTS reconcile_note text;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'ck_vr_record_kind'
    ) THEN
        ALTER TABLE volume.volume_record
            ADD CONSTRAINT ck_vr_record_kind CHECK (record_kind IN ('REQUEST', 'ACTUAL'));
    END IF;
END $$;

CREATE INDEX IF NOT EXISTS ix_vr_parent ON volume.volume_record (parent_record_id)
    WHERE parent_record_id IS NOT NULL;
