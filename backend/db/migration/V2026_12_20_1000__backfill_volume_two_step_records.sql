-- Migration: Chuyển đổi toàn bộ bản ghi sản lượng seed/cũ (độc lập) sang mô hình 2 bước liên kết (Yêu cầu KH -> Thực tế)
-- để đồng bộ nghiệp vụ đối chiếu trên toàn bộ dữ liệu mẫu.
ALTER TABLE volume.volume_record DISABLE TRIGGER trg_volume_record_guard;

DO $$
DECLARE
    rec RECORD;
    req_id uuid;
BEGIN
    FOR rec IN
        SELECT *
        FROM volume.volume_record
        WHERE record_kind = 'ACTUAL'
          AND parent_record_id IS NULL
    LOOP
        req_id := gen_random_uuid();

        INSERT INTO volume.volume_record (
            id, period_id, service_code, occurred_on, quantity, uom,
            source, import_batch_id, reference, status, note,
            record_kind, parent_record_id,
            created_at, created_by, created_by_name,
            reconciled_by, reconciled_by_name, reconciled_at, reconcile_note
        )
        VALUES (
            req_id,
            rec.period_id,
            rec.service_code,
            rec.occurred_on,
            rec.quantity,
            rec.uom,
            CASE WHEN rec.source = 'IMPORT' THEN 'MANUAL' ELSE rec.source END,
            NULL,
            NULL,
            rec.status,
            COALESCE(rec.note, 'Yêu cầu khách hàng (dữ liệu đồng bộ)'),
            'REQUEST',
            NULL,
            rec.created_at - interval '1 hour',
            COALESCE(rec.created_by, '0192f0a1-0000-7000-8000-000000000003'::uuid),
            COALESCE(rec.created_by_name, 'Lê Văn Cường'),
            CASE WHEN rec.status = 'CONFIRMED' THEN COALESCE(rec.reconciled_by, '0192f0a1-0000-7000-8000-000000000010'::uuid) ELSE NULL END,
            CASE WHEN rec.status = 'CONFIRMED' THEN COALESCE(rec.reconciled_by_name, 'Trần Đình Trọng') ELSE NULL END,
            CASE WHEN rec.status = 'CONFIRMED' THEN COALESCE(rec.reconciled_at, rec.created_at) ELSE NULL END,
            CASE WHEN rec.status = 'CONFIRMED' THEN COALESCE(rec.reconcile_note, 'Khớp số liệu yêu cầu và thực tế') ELSE NULL END
        );

        UPDATE volume.volume_record
        SET parent_record_id = req_id,
            created_by = COALESCE(created_by, '0192f0a1-0000-7000-8000-000000000003'::uuid),
            created_by_name = COALESCE(created_by_name, 'Lê Văn Cường'),
            reconciled_by = CASE WHEN status = 'CONFIRMED' THEN COALESCE(reconciled_by, '0192f0a1-0000-7000-8000-000000000010'::uuid) ELSE NULL END,
            reconciled_by_name = CASE WHEN status = 'CONFIRMED' THEN COALESCE(reconciled_by_name, 'Trần Đình Trọng') ELSE NULL END,
            reconciled_at = CASE WHEN status = 'CONFIRMED' THEN COALESCE(reconciled_at, created_at) ELSE NULL END,
            reconcile_note = CASE WHEN status = 'CONFIRMED' THEN COALESCE(reconcile_note, 'Khớp số liệu yêu cầu và thực tế') ELSE NULL END
        WHERE id = rec.id;
    END LOOP;
END $$;

ALTER TABLE volume.volume_record ENABLE TRIGGER trg_volume_record_guard;
