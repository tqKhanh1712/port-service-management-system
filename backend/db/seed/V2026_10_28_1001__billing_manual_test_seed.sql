-- Contract fixture for Billing Sprint 1 demo.
INSERT INTO contract.contract
    (id, number, customer_id, title, effective_from, effective_to, value, currency,
     payment_days, payment_method, status, requires_esign, signing_state,
     owner_department_id, approved_at, activated_at, created_by, updated_by)
VALUES
    ('0192f0b1-0000-7000-8000-000000000001', 'HD-DEMO-F07-2026',
     '0192f0b0-0000-7000-8000-000000000001', 'Hợp đồng mẫu kiểm thử Billing',
     '2026-01-01', '2026-12-31', 200000000, 'VND', 30, 'BANK_TRANSFER',
     'ACTIVE', false, 'NOT_REQUIRED', '0192f0a0-0000-7000-8000-000000000001',
     '2026-01-01 00:00:00+07', '2026-01-01 00:00:00+07',
     '0192f0a1-0000-7000-8000-000000000001', '0192f0a1-0000-7000-8000-000000000001');

INSERT INTO contract.contract_service (id, contract_id, service_code, mandatory, valid_from) VALUES
    ('0192f0b2-0000-7000-8000-000000000001', '0192f0b1-0000-7000-8000-000000000001',
     'CONT20_HANDLING', true, '2026-01-01'),
    ('0192f0b2-0000-7000-8000-000000000002', '0192f0b1-0000-7000-8000-000000000001',
     'STORAGE_DAY', false, '2026-01-01');

INSERT INTO contract.contract_terms
    (id, contract_id, valid_from, effective_to, payment_days, payment_method)
VALUES
    ('0192f0b3-0000-7000-8000-000000000001',
     '0192f0b1-0000-7000-8000-000000000001', '2026-01-01', '2026-12-31',
     30, 'BANK_TRANSFER');

