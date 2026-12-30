-- Only the operations lead may lock a volume period.
-- Keep this as a forward migration: the original identity seed may already be applied.
UPDATE identity.role
SET permissions = array_remove(permissions, 'Volume.Lock')
WHERE code = 'OPERATIONS';
