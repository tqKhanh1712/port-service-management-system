-- F05 §4.2: Index tăng tốc truy vấn phiên bản mới nhất của chuỗi (scope, scope_key, service_type).
CREATE INDEX IF NOT EXISTS ix_pl_chain_latest
    ON pricing.price_list(scope, scope_key, service_type, list_version DESC)
    INCLUDE (id);
