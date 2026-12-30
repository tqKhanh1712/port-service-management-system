ALTER TABLE volume.import_batch
    DROP CONSTRAINT uq_import_batch_period_sha;

CREATE UNIQUE INDEX uq_import_batch_period_sha
    ON volume.import_batch (period_id, sha256)
    WHERE status = 'VALIDATED';
