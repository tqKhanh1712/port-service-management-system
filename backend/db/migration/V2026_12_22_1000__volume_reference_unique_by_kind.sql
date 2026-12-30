-- Phân biệt unique reference theo cả record_kind (REQUEST vs ACTUAL) để dòng thực tế có thể mang cùng mã tham chiếu với dòng yêu cầu.
DROP INDEX IF EXISTS volume.uq_volume_reference;
CREATE UNIQUE INDEX uq_volume_reference
    ON volume.volume_record (period_id, source, record_kind, reference)
    WHERE reference IS NOT NULL;
