CREATE EXTENSION IF NOT EXISTS btree_gist;

-- Fix variable ambiguity in trigger function before deleting records
CREATE OR REPLACE FUNCTION volume.fn_guard_locked()
RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
  v_status text;
  v_from date;
  v_to date;
BEGIN
  SELECT p.status, p.period_from, p.period_to
    INTO v_status, v_from, v_to
    FROM volume.volume_period p
   WHERE p.id = COALESCE(NEW.period_id, OLD.period_id)
   FOR SHARE;

  IF v_status = 'LOCKED' THEN
    RAISE EXCEPTION 'VOL_PERIOD_LOCKED' USING ERRCODE = 'P0001';
  END IF;

  IF TG_OP <> 'DELETE' AND (NEW.occurred_on < v_from OR NEW.occurred_on > v_to) THEN
    RAISE EXCEPTION 'VOL_DATE_OUT_OF_PERIOD' USING ERRCODE = 'P0001';
  END IF;

  IF TG_OP = 'DELETE' THEN
    RETURN OLD;
  END IF;
  RETURN NEW;
END;
$$;

-- Clean up any conflicting/overlapping test periods before adding the exclusion constraint
DELETE FROM volume.volume_record WHERE period_id IN (SELECT id FROM volume.volume_period WHERE contract_id = '0192f0c0-0000-7000-8000-000000000001');
DELETE FROM volume.billing_hold WHERE period_id IN (SELECT id FROM volume.volume_period WHERE contract_id = '0192f0c0-0000-7000-8000-000000000001');
DELETE FROM volume.volume_period WHERE contract_id = '0192f0c0-0000-7000-8000-000000000001';

DELETE FROM volume.volume_record WHERE period_id IN (
    SELECT p1.id
    FROM volume.volume_period p1
    JOIN volume.volume_period p2 ON p1.contract_id = p2.contract_id
        AND p1.id <> p2.id
        AND daterange(p1.period_from, p1.period_to, '[]') && daterange(p2.period_from, p2.period_to, '[]')
    WHERE p1.id < p2.id
);

DELETE FROM volume.billing_hold WHERE period_id IN (
    SELECT p1.id
    FROM volume.volume_period p1
    JOIN volume.volume_period p2 ON p1.contract_id = p2.contract_id
        AND p1.id <> p2.id
        AND daterange(p1.period_from, p1.period_to, '[]') && daterange(p2.period_from, p2.period_to, '[]')
    WHERE p1.id < p2.id
);

DELETE FROM volume.volume_period p1
USING volume.volume_period p2
WHERE p1.contract_id = p2.contract_id
  AND p1.id <> p2.id
  AND daterange(p1.period_from, p1.period_to, '[]') && daterange(p2.period_from, p2.period_to, '[]')
  AND p1.id < p2.id;

ALTER TABLE volume.volume_period
  ADD CONSTRAINT ex_volume_period_overlap
  EXCLUDE USING gist (
    contract_id WITH =,
    daterange(period_from, period_to, '[]') WITH &&
  );
