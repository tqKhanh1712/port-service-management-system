-- Grant Audit.Read to operations roles so Volume period operators and leads can open the Audit Timeline.
UPDATE identity.role
SET permissions = array_append(permissions, 'Audit.Read')
WHERE code IN ('OPERATIONS', 'OPERATIONS_LEAD')
  AND NOT ('Audit.Read' = ANY (permissions));
