-- Cho phép hành động SIGN trong volume.period_lock_history khi người phụ trách ký xác nhận kỳ sản lượng.
DO $$
DECLARE
    constraint_rec RECORD;
BEGIN
    FOR constraint_rec IN
        SELECT conname
        FROM pg_constraint
        WHERE conrelid = 'volume.period_lock_history'::regclass
          AND contype = 'c'
          AND pg_get_constraintdef(oid) LIKE '%action%'
    LOOP
        EXECUTE format('ALTER TABLE volume.period_lock_history DROP CONSTRAINT %I', constraint_rec.conname);
    END LOOP;
END $$;

ALTER TABLE volume.period_lock_history
    ADD CONSTRAINT period_lock_history_action_check
        CHECK (action IN ('LOCK', 'REOPEN', 'HOLD', 'RELEASE', 'SIGN'));
