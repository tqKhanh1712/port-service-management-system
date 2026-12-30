CREATE OR REPLACE FUNCTION volume.fn_guard_locked()
RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
  period_status text;
  period_from date;
  period_to date;
BEGIN
  SELECT status, period_from, period_to
    INTO period_status, period_from, period_to
    FROM volume.volume_period
   WHERE id = COALESCE(NEW.period_id, OLD.period_id)
   FOR SHARE;

  IF period_status = 'LOCKED' THEN
    RAISE EXCEPTION 'VOL_PERIOD_LOCKED' USING ERRCODE = 'P0001';
  END IF;

  IF TG_OP <> 'DELETE' AND (NEW.occurred_on < period_from OR NEW.occurred_on > period_to) THEN
    RAISE EXCEPTION 'VOL_DATE_OUT_OF_PERIOD' USING ERRCODE = 'P0001';
  END IF;

  IF TG_OP = 'DELETE' THEN
    RETURN OLD;
  END IF;
  RETURN NEW;
END;
$$;

CREATE TRIGGER trg_volume_record_guard
BEFORE INSERT OR UPDATE OR DELETE ON volume.volume_record
FOR EACH ROW EXECUTE FUNCTION volume.fn_guard_locked();

CREATE OR REPLACE FUNCTION volume.fn_guard_locked_period()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
  IF OLD.status = 'LOCKED'
     AND (NEW.status <> 'REOPENED'
       OR NEW.contract_id <> OLD.contract_id
       OR NEW.customer_id <> OLD.customer_id
       OR NEW.period_from <> OLD.period_from
       OR NEW.period_to <> OLD.period_to
       OR NEW.lock_seq <> OLD.lock_seq) THEN
    RAISE EXCEPTION 'VOL_PERIOD_LOCKED' USING ERRCODE = 'P0001';
  END IF;
  RETURN NEW;
END;
$$;

CREATE TRIGGER trg_volume_period_guard
BEFORE UPDATE ON volume.volume_period
FOR EACH ROW EXECUTE FUNCTION volume.fn_guard_locked_period();
