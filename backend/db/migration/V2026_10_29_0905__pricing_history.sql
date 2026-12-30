-- F05 §4.10: Bảng lịch sử thay đổi bảng giá (append-only snapshots, bảo toàn ngay cả khi sửa tên dịch vụ hoặc dòng nháp).
CREATE TABLE pricing.price_list_history (
    id uuid PRIMARY KEY,
    price_list_id uuid NOT NULL REFERENCES pricing.price_list(id) ON DELETE CASCADE,
    actor_id uuid NOT NULL,
    actor_name text NOT NULL,
    action text NOT NULL,
    comment text,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    before_snapshot jsonb,
    snapshot jsonb NOT NULL
);
CREATE INDEX ix_price_list_history ON pricing.price_list_history(price_list_id, occurred_at DESC);
