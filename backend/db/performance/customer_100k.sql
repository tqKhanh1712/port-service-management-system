-- Disposable performance database only. Not a Flyway migration and never included in normal dev seed.
-- Existing demo data is preserved; load 100,000 customers split across two departments and both statuses.
INSERT INTO customer.customer
    (id, code, name, tax_code, address, representative, contacts, status, status_reason,
     owner_department_id, created_at, created_by, updated_at, updated_by)
SELECT
    ('c0200000-0000-4000-8000-' || lpad(n::text, 12, '0'))::uuid,
    'KH' || (700000 + n)::text,
    'Performance Logistics ' || lpad(n::text, 6, '0'),
    '88' || lpad(n::text, 8, '0'),
    'Performance address ' || n, '{}', '[]',
    CASE WHEN n % 5 = 0 THEN 'SUSPENDED' ELSE 'ACTIVE' END,
    CASE WHEN n % 5 = 0 THEN 'Performance test suspension' END,
    CASE WHEN n % 2 = 0 THEN '0192f0a0-0000-7000-8000-000000000001'::uuid
         ELSE '0192f0a0-0000-7000-8000-000000000004'::uuid END,
    timestamptz '2026-01-01 00:00:00+00' + n * interval '1 second',
    '0192f0a1-0000-7000-8000-000000000001'::uuid,
    timestamptz '2026-01-01 00:00:00+00' + n * interval '1 second',
    '0192f0a1-0000-7000-8000-000000000001'::uuid
FROM generate_series(0, 99999) AS n
ON CONFLICT (id) DO NOTHING;
ANALYZE customer.customer;
