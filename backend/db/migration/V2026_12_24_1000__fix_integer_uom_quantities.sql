-- Migration: Chuẩn hóa các bản ghi có đơn vị tính đếm nguyên (CONT20, CONT40, CONT45, TEU, TRIP, SET)
-- đang chứa số thập phân về số nguyên dương (>= 1).
ALTER TABLE volume.volume_record DISABLE TRIGGER trg_volume_record_guard;

UPDATE volume.volume_record
SET quantity = GREATEST(1, ROUND(quantity))
WHERE UPPER(uom) IN ('CONT20', 'CONT40', 'CONT45', 'TEU', 'TRIP', 'SET')
  AND quantity <> TRUNC(quantity);

ALTER TABLE volume.volume_record ENABLE TRIGGER trg_volume_record_guard;
