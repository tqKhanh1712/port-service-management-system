-- Volume demo data: an active contract, one open period and representative records.
INSERT INTO contract.contract (
    id, number, customer_id, title, effective_from, effective_to, value, currency,
    payment_days, payment_method, status, requires_esign, signing_state, owner_department_id,
    approved_at, activated_at, created_by, updated_by)
VALUES (
    '0192f0c0-0000-7000-8000-000000000101',
    'HD-2026-900101',
    '0192f0b0-0000-7000-8000-000000000001',
    'Hợp đồng dịch vụ khai thác cảng mẫu',
    '2026-01-01', '2026-12-31', 0, 'VND', 30, 'BANK_TRANSFER',
    'ACTIVE', false, 'NOT_REQUIRED', '0192f0a0-0000-7000-8000-000000000001',
    '2026-01-01 00:00:00+07', '2026-01-01 00:00:00+07',
    '0192f0a1-0000-7000-8000-000000000001',
    '0192f0a1-0000-7000-8000-000000000001')
ON CONFLICT (id) DO NOTHING;

INSERT INTO contract.contract_service (id, contract_id, service_code, mandatory, valid_from)
VALUES
    ('0192f0c1-0000-7000-8000-000000000101', '0192f0c0-0000-7000-8000-000000000101', 'CONT20_HANDLING', true, '2026-01-01'),
    ('0192f0c1-0000-7000-8000-000000000102', '0192f0c0-0000-7000-8000-000000000101', 'STORAGE_DAY', false, '2026-01-01'),
    ('0192f0c1-0000-7000-8000-000000000103', '0192f0c0-0000-7000-8000-000000000101', 'CONT40_HANDLING', false, '2026-01-01')
ON CONFLICT (id) DO NOTHING;

INSERT INTO contract.contract_terms
    (id, contract_id, valid_from, effective_to, payment_days, payment_method)
VALUES
    ('0192f0c4-0000-7000-8000-000000000101',
     '0192f0c0-0000-7000-8000-000000000101', '2026-01-01', '2026-12-31',
     30, 'BANK_TRANSFER')
ON CONFLICT (id) DO NOTHING;

INSERT INTO volume.volume_period (
    id, contract_id, customer_id, period_from, period_to, status, created_by)
VALUES (
    '0192f0c2-0000-7000-8000-000000000101',
    '0192f0c0-0000-7000-8000-000000000101',
    '0192f0b0-0000-7000-8000-000000000001',
    '2026-11-01', '2026-11-30', 'OPEN',
    '0192f0a1-0000-7000-8000-000000000001')
ON CONFLICT (id) DO NOTHING;

INSERT INTO volume.volume_record (
    id, period_id, service_code, occurred_on, quantity, uom, source, reference, status, note)
VALUES
    ('0192f0c3-0000-7000-8000-000000000101', '0192f0c2-0000-7000-8000-000000000101',
     'CONT20_HANDLING', '2026-11-01', 42, 'CONT20', 'API', 'DEMO-2026-11-01-001', 'CONFIRMED', 'Dữ liệu mẫu demo'),
    ('0192f0c3-0000-7000-8000-000000000102', '0192f0c2-0000-7000-8000-000000000101',
     'STORAGE_DAY', '2026-11-01', 18, 'CONT_DAY', 'API', 'DEMO-2026-11-01-002', 'CONFIRMED', 'Dữ liệu mẫu demo')
ON CONFLICT (id) DO NOTHING;
