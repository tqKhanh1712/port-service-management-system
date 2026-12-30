-- F05 §4.6, §5.5: Sổ cái bằng chứng sử dụng giá (price_usage & price_usage_segment).
-- Ghi trong cùng transaction với Billing; giúp bảo vệ tính bất biến của bảng thanh toán và chặn tạo/duyệt bảng giá ưu tiên cao hơn hồi tố vào kỳ đã thu tiền.
CREATE TABLE IF NOT EXISTS pricing.price_usage (
    id uuid PRIMARY KEY,
    contract_id uuid NOT NULL,
    customer_id uuid NOT NULL,
    valid_from date NOT NULL,
    valid_to date NOT NULL CHECK (valid_to >= valid_from),
    requested_services text[] NOT NULL,
    captured_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS pricing.price_usage_segment (
    id uuid PRIMARY KEY,
    usage_id uuid NOT NULL REFERENCES pricing.price_usage(id) ON DELETE CASCADE,
    price_list_id uuid NOT NULL REFERENCES pricing.price_list(id),
    service_code text NOT NULL,
    scope text NOT NULL,
    valid_from date NOT NULL,
    valid_to date NOT NULL CHECK (valid_to >= valid_from),
    snapshot jsonb NOT NULL,
    UNIQUE (usage_id, service_code, valid_from)
);

CREATE INDEX IF NOT EXISTS ix_price_usage_contract ON pricing.price_usage(contract_id, valid_to);
CREATE INDEX IF NOT EXISTS ix_price_usage_customer ON pricing.price_usage(customer_id, valid_to);
CREATE INDEX IF NOT EXISTS ix_price_usage_source ON pricing.price_usage_segment(price_list_id);
