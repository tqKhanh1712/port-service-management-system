-- More F06-like input rows for repeatedly creating F07 sheets in dev/test.
-- Every period belongs to the active demo contract and contains both allowed services.
-- One ORIGINAL sheet is allowed per contract/period; these eight periods start unused.
WITH months(month_no) AS (VALUES (1),(2),(3),(4),(5),(6),(11),(12))
INSERT INTO billing.demo_period (id, contract_id, period_from, period_to, status, lock_seq)
SELECT ('0192f0f0-0000-7000-8000-' || lpad((month_no + 10)::text, 12, '0'))::uuid,
       '0192f0b1-0000-7000-8000-000000000001'::uuid,
       make_date(2026, month_no, 1),
       (make_date(2026, month_no, 1) + interval '1 month - 1 day')::date,
       'LOCKED', 1
FROM months;

WITH months(month_no) AS (VALUES (1),(2),(3),(4),(5),(6),(11),(12)),
periods AS (
    SELECT month_no,
           ('0192f0f0-0000-7000-8000-' || lpad((month_no + 10)::text, 12, '0'))::uuid AS period_id,
           make_date(2026, month_no, 1) AS first_day,
           (make_date(2026, month_no, 1) + interval '1 month - 1 day')::date AS last_day
    FROM months
)
INSERT INTO billing.demo_volume
    (id, period_id, service_code, segment_from, segment_to, quantity)
SELECT ('0192f0f1-0000-7000-8000-' || lpad((month_no * 10 + service_no)::text, 12, '0'))::uuid,
       period_id, service_code, first_day, last_day, quantity
FROM periods
CROSS JOIN LATERAL (VALUES
    (1, 'CONT20_HANDLING', (month_no + 4)::numeric(20,3)),
    (2, 'STORAGE_DAY', (month_no * 3 + 9)::numeric(20,3))
) AS lines(service_no, service_code, quantity);
