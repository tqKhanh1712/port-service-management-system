-- F05 §4.1: Sổ tham chiếu dịch vụ từ các module khác (Volume, Billing...) để chặn đổi đơn vị tính (UoM) khi dịch vụ đã phát sinh dữ liệu.
CREATE TABLE IF NOT EXISTS pricing.service_reference (
    service_code text NOT NULL REFERENCES pricing.service(code),
    document_type text NOT NULL,
    document_id uuid NOT NULL,
    PRIMARY KEY (service_code, document_type, document_id)
);
