-- Góp ý giảng viên:
-- 1. Siết quyền xem Audit: thu hồi Audit.Read khỏi nhân viên thường (SALES, OPERATIONS, ACCOUNTANT);
--    chỉ giữ cho cấp quản lý / Pháp chế / Ban Giám đốc / Quản trị.
-- 2. Ghi chú chỉnh sửa trực tiếp trên tài liệu Hợp đồng / Phụ lục (contract.review_note).
-- 3. Bổ sung trường đối soát sản lượng khách hàng báo & người ký xác nhận chịu trách nhiệm cho Sản lượng.
-- 4. Cho phép Phụ lục hợp đồng tham gia luồng ký điện tử (ADDENDUM signing).

-- (1) Siết phân quyền xem nhật ký Audit
UPDATE identity.role
SET permissions = array_remove(permissions, 'Audit.Read')
WHERE code IN ('SALES', 'OPERATIONS', 'ACCOUNTANT')
  AND 'Audit.Read' = ANY (permissions);

-- (2) Bảng ghi chú chỉnh sửa tài liệu khi xem PDF trực tiếp trên web
CREATE TABLE IF NOT EXISTS contract.review_note (
    id            uuid        PRIMARY KEY,
    document_type text        NOT NULL CHECK (document_type IN ('CONTRACT', 'ADDENDUM')),
    document_id   uuid        NOT NULL,
    section_ref   text,
    content       text        NOT NULL,
    author_id     uuid        NOT NULL,
    author_name   text        NOT NULL,
    resolved      boolean     NOT NULL DEFAULT false,
    resolved_by   uuid,
    resolved_at   timestamptz,
    created_at    timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_contract_review_note_doc
    ON contract.review_note (document_type, document_id, created_at DESC);

-- (3) Cột đối soát số liệu khách hàng báo & chữ ký xác nhận trách nhiệm cho Sản lượng
ALTER TABLE volume.volume_record
    ADD COLUMN IF NOT EXISTS customer_reported_qty numeric(18,3),
    ADD COLUMN IF NOT EXISTS confirmed_by          uuid,
    ADD COLUMN IF NOT EXISTS confirmed_by_name     text,
    ADD COLUMN IF NOT EXISTS confirmed_at          timestamptz;

ALTER TABLE volume.volume_period
    ADD COLUMN IF NOT EXISTS locked_by_name text,
    ADD COLUMN IF NOT EXISTS signed_by      uuid,
    ADD COLUMN IF NOT EXISTS signed_by_name text,
    ADD COLUMN IF NOT EXISTS signed_at      timestamptz,
    ADD COLUMN IF NOT EXISTS signature_hash text;

-- (4) Trạng thái ký điện tử cho Phụ lục hợp đồng
ALTER TABLE contract.addendum
    ADD COLUMN IF NOT EXISTS requires_esign boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS signing_state  text    NOT NULL DEFAULT 'NOT_REQUIRED';

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conname = 'ck_addendum_signing_state'
          AND conrelid = 'contract.addendum'::regclass
    ) THEN
        ALTER TABLE contract.addendum
            ADD CONSTRAINT ck_addendum_signing_state
            CHECK (signing_state IN ('NOT_REQUIRED', 'PENDING', 'IN_PROGRESS', 'SIGNED', 'FAILED'));
    END IF;
END $$;

