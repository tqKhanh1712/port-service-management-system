-- Xác thực OTP qua SMS trước khi ký (chống ký ké) + Hộp thư SMS giả lập môi trường Dev/Demo

-- 1. Thêm cột số điện thoại cho tài khoản nhân viên
ALTER TABLE identity.app_user
    ADD COLUMN IF NOT EXISTS phone_number text;

-- Gán SĐT demo mặc định cho các tài khoản sẵn có (nếu chưa có)
UPDATE identity.app_user
SET phone_number = CASE lower(username)
    WHEN 'director' THEN '0901000001'
    WHEN 'salesmgr' THEN '0901000002'
    WHEN 'sales01'  THEN '0901000003'
    WHEN 'opslead'  THEN '0901000004'
    WHEN 'ops01'    THEN '0901000005'
    WHEN 'acc01'    THEN '0901000006'
    WHEN 'chiefacc' THEN '0901000007'
    WHEN 'legal01'  THEN '0901000008'
    WHEN 'admin'    THEN '0901000009'
    ELSE '0909' || lpad((abs(hashtext(username)) % 1000000)::text, 6, '0')
END
WHERE phone_number IS NULL;

-- 2. Bảng phiên xác thực OTP ký số (chỉ lưu mã băm SHA-256, hiệu lực ngắn, dùng 1 lần)
CREATE TABLE IF NOT EXISTS esign.signing_otp_challenge (
    id            uuid        PRIMARY KEY,
    user_id       uuid        NOT NULL,
    phone_number  text        NOT NULL,
    document_type text        NOT NULL,
    document_id   uuid        NOT NULL,
    code_hash     text        NOT NULL,
    attempts      int         NOT NULL DEFAULT 0,
    max_attempts  int         NOT NULL DEFAULT 5,
    expires_at    timestamptz NOT NULL,
    verified_at   timestamptz,
    used_at       timestamptz,
    created_at    timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_signing_otp_user_doc
    ON esign.signing_otp_challenge (user_id, document_type, document_id, created_at DESC);

-- 3. Bảng hộp thư SMS giả lập (chỉ dùng cho SimulatorSmsSender ở môi trường Dev/Demo)
CREATE TABLE IF NOT EXISTS esign.sms_simulator_message (
    id             uuid        PRIMARY KEY,
    phone_number   text        NOT NULL,
    recipient_name text        NOT NULL,
    sender         text        NOT NULL DEFAULT 'PortFlow',
    body           text        NOT NULL,
    document_type  text,
    document_id    uuid,
    created_at     timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_sms_simulator_phone_created
    ON esign.sms_simulator_message (phone_number, created_at DESC);
CREATE INDEX IF NOT EXISTS ix_sms_simulator_created
    ON esign.sms_simulator_message (created_at DESC);

-- 4. Bổ sung số liệu đối soát mẫu trên các bản ghi thuộc kỳ ĐANG MỞ / MỞ LẠI để minh họa dòng khớp & dòng lệch
UPDATE volume.volume_record r
SET customer_reported_qty = CASE
    WHEN r.status = 'PENDING_RECONCILE' AND r.quantity >= 4 THEN GREATEST(0, r.quantity - 2)
    ELSE r.quantity
END
WHERE r.customer_reported_qty IS NULL
  AND EXISTS (
      SELECT 1 FROM volume.volume_period p
      WHERE p.id = r.period_id AND p.status <> 'LOCKED'
  );
