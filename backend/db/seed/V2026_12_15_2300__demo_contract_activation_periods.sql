-- Explicit activation evidence for the two demo contracts only.
INSERT INTO contract.contract_active_period
    (id, contract_id, valid_from, valid_to, reason, recorded_at)
SELECT seed.period_id, c.id, DATE '2026-01-01', DATE '2026-12-31', 'ACTIVATION', c.activated_at
FROM (VALUES
    ('0192f0b1-0000-7000-8000-000000000001'::uuid, '0192f0b1-0000-7000-8000-000000000201'::uuid),
    ('0192f0c0-0000-7000-8000-000000000101'::uuid, '0192f0c0-0000-7000-8000-000000000201'::uuid)
) AS seed(contract_id, period_id)
JOIN contract.contract c ON c.id = seed.contract_id
WHERE c.status IN ('ACTIVE', 'EXPIRED')
  AND NOT c.requires_esign
  AND c.approved_at = TIMESTAMPTZ '2026-01-01 00:00:00+07'
  AND c.activated_at = TIMESTAMPTZ '2026-01-01 00:00:00+07'
  AND c.effective_from = DATE '2026-01-01'
  AND c.effective_to = DATE '2026-12-31'
  AND NOT EXISTS (SELECT 1 FROM contract.contract_active_period p WHERE p.contract_id = c.id);
