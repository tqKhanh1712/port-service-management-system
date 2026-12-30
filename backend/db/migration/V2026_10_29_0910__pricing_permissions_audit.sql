-- F05 §4.2, §4.10: Cấp quyền Catalog.Read & Pricing.ManageStandard, thêm snapshot tên dịch vụ trên dòng bảng giá và index danh sách.
UPDATE identity.role SET permissions = array_append(permissions, 'Catalog.Read')
WHERE NOT ('Catalog.Read' = ANY(permissions));

UPDATE identity.role SET permissions = array_append(permissions, 'Pricing.ManageStandard')
WHERE code IN ('SALES', 'SALES_MANAGER') AND NOT ('Pricing.ManageStandard' = ANY(permissions));

ALTER TABLE pricing.price_list_line ADD COLUMN IF NOT EXISTS service_name_snapshot text;
UPDATE pricing.price_list_line l SET service_name_snapshot = s.name
FROM pricing.service s
WHERE s.code = l.service_code AND l.service_name_snapshot IS NULL;

CREATE INDEX IF NOT EXISTS ix_pl_list ON pricing.price_list(created_at DESC, id DESC);
CREATE INDEX IF NOT EXISTS ix_pl_department_list ON pricing.price_list(owner_department_id, created_at DESC, id DESC);
