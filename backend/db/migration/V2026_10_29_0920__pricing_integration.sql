-- F05 §4.9: Bảng thông báo người dùng và theo dõi cảnh báo hết hạn / áp phụ lục.
CREATE TABLE IF NOT EXISTS pricing.expiry_notice (
    price_list_id uuid NOT NULL REFERENCES pricing.price_list(id),
    valid_to date NOT NULL,
    days_before int NOT NULL CHECK (days_before IN (30, 15, 7)),
    event_id uuid NOT NULL,
    PRIMARY KEY (price_list_id, valid_to, days_before)
);

CREATE TABLE IF NOT EXISTS pricing.notification (
    id uuid PRIMARY KEY,
    event_id uuid NOT NULL,
    user_id uuid NOT NULL,
    kind text NOT NULL,
    title text NOT NULL,
    body text NOT NULL,
    href text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    read_at timestamptz,
    UNIQUE (event_id, user_id)
);
CREATE INDEX IF NOT EXISTS ix_pricing_notification_user ON pricing.notification(user_id, created_at DESC);

CREATE TABLE IF NOT EXISTS pricing.addendum_application (
    addendum_id uuid PRIMARY KEY,
    event_id uuid NOT NULL,
    contract_id uuid NOT NULL,
    status text NOT NULL CHECK (status IN ('APPLIED', 'NEEDS_ADJUSTMENT')),
    error_code text,
    detail text,
    price_list_ids uuid[] NOT NULL DEFAULT '{}',
    created_at timestamptz NOT NULL DEFAULT now()
);
