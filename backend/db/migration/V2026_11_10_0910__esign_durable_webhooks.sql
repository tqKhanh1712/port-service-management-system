ALTER TABLE esign.webhook_inbox ADD COLUMN payload jsonb;
ALTER TABLE esign.webhook_inbox ADD COLUMN processed_at timestamptz;
ALTER TABLE esign.webhook_inbox ADD COLUMN last_error text;
CREATE INDEX ix_esign_inbox_pending ON esign.webhook_inbox(received_at) WHERE processed_at IS NULL;
ALTER TABLE esign.signing_session DROP CONSTRAINT ck_ss_envelope;
ALTER TABLE esign.signing_session ADD CONSTRAINT ck_ss_envelope CHECK
    (status NOT IN ('IN_PROGRESS','SIGNED') OR envelope_id IS NOT NULL);
ALTER TABLE esign.signing_session DROP CONSTRAINT ck_ss_signed;
ALTER TABLE esign.signing_session ADD CONSTRAINT ck_ss_signed CHECK
    (status <> 'SIGNED' OR (signed_file_id IS NOT NULL AND signed_file_sha256 ~ '^[0-9a-f]{64}$'));
ALTER TABLE esign.signing_session ADD CONSTRAINT ck_ss_hash CHECK(file_sha256 ~ '^[0-9a-f]{64}$');
ALTER TABLE esign.signing_signer ADD CONSTRAINT ck_signer_order CHECK(signer_order > 0);
