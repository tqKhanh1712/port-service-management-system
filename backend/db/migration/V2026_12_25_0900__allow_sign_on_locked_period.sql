-- Cho phép ghi nhận chữ ký xác nhận (signed_by, signed_at, signature_hash) lên kỳ đang ở trạng thái LOCKED
-- mà vẫn khóa chặt contract_id, customer_id, period_from, period_to, lock_seq và status.
CREATE OR REPLACE FUNCTION volume.fn_guard_locked_period()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
  IF OLD.status = 'LOCKED' THEN
    IF NEW.status IN ('REOPENED', 'LOCKED')
       AND NEW.contract_id = OLD.contract_id
       AND NEW.customer_id = OLD.customer_id
       AND NEW.period_from = OLD.period_from
       AND NEW.period_to = OLD.period_to
       AND NEW.lock_seq = OLD.lock_seq THEN
      RETURN NEW;
    END IF;
    RAISE EXCEPTION 'VOL_PERIOD_LOCKED' USING ERRCODE = 'P0001';
  END IF;
  RETURN NEW;
END;
$$;
