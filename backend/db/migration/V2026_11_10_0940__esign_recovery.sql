ALTER TABLE esign.webhook_inbox ADD COLUMN attempts integer NOT NULL DEFAULT 0;
ALTER TABLE esign.webhook_inbox ADD COLUMN next_attempt_at timestamptz NOT NULL DEFAULT now();
CREATE INDEX ix_webhook_due ON esign.webhook_inbox(next_attempt_at) WHERE processed_at IS NULL;
CREATE TABLE esign.approval_receipt (
    instance_id uuid PRIMARY KEY,
    processed_at timestamptz NOT NULL DEFAULT now()
);
