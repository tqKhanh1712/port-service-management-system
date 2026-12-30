-- F06-like locked October period used by the Billing create form in dev/test.
INSERT INTO billing.demo_period (id,contract_id,period_from,period_to,status,lock_seq) VALUES
('0192f0f0-0000-7000-8000-000000000001',
 '0192f0b1-0000-7000-8000-000000000001','2026-10-01','2026-10-31','LOCKED',1);

INSERT INTO billing.demo_volume
    (id,period_id,service_code,segment_from,segment_to,quantity) VALUES
('0192f0f1-0000-7000-8000-000000000001',
 '0192f0f0-0000-7000-8000-000000000001','CONT20_HANDLING','2026-10-01','2026-10-31',10),
('0192f0f1-0000-7000-8000-000000000002',
 '0192f0f0-0000-7000-8000-000000000001','STORAGE_DAY','2026-10-01','2026-10-31',30);
