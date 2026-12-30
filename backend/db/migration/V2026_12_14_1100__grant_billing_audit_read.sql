-- Grant Audit.Read to accounting roles so Payment Sheet creators/reviewers can view the audit timeline link.
UPDATE identity.role
SET permissions = array_append(permissions, 'Audit.Read')
WHERE code IN ('ACCOUNTANT', 'CHIEF_ACCOUNTANT')
  AND NOT ('Audit.Read' = ANY (permissions));
