-- Migration: Phân tách tài khoản Nhân viên Khai thác (ops01) và Trưởng phòng Khai thác (opslead)

-- 1. Thêm tài khoản opslead vào identity.app_user
INSERT INTO identity.app_user (id, username, full_name, email, department_id, active, sync_source)
VALUES (
    '0192f0a1-0000-7000-8000-000000000010',
    'opslead',
    'Trần Đình Trọng',
    'trong.td@abc.vn',
    '0192f0a0-0000-7000-8000-000000000002',
    true,
    'SEED'
)
ON CONFLICT (id) DO UPDATE SET
    username = EXCLUDED.username,
    full_name = EXCLUDED.full_name,
    email = EXCLUDED.email,
    department_id = EXCLUDED.department_id;

-- 2. Đặt Trưởng phòng Khai thác (KT) là opslead
UPDATE identity.department
SET head_user_id = '0192f0a1-0000-7000-8000-000000000010'
WHERE code = 'KT';

-- 3. Tách vai trò: ops01 chỉ là OPERATIONS (Nhân viên Khai thác)
DELETE FROM identity.user_role
WHERE user_id = '0192f0a1-0000-7000-8000-000000000003'
  AND role_code = 'OPERATIONS_LEAD';

INSERT INTO identity.user_role (user_id, role_code)
VALUES ('0192f0a1-0000-7000-8000-000000000003', 'OPERATIONS')
ON CONFLICT DO NOTHING;

-- 4. opslead nhận vai trò OPERATIONS_LEAD (Trưởng phòng Khai thác)
INSERT INTO identity.user_role (user_id, role_code)
VALUES ('0192f0a1-0000-7000-8000-000000000010', 'OPERATIONS_LEAD')
ON CONFLICT DO NOTHING;
