CREATE TABLE volume.import_batch (
    id           uuid PRIMARY KEY,
    period_id    uuid NOT NULL REFERENCES volume.volume_period(id),
    file_name    text NOT NULL,
    sha256       char(64) NOT NULL,
    storage_key  text,
    status       text NOT NULL CHECK (status IN ('VALIDATED','COMMITTED','FAILED','DISCARDED')),
    total_rows   int NOT NULL DEFAULT 0 CHECK (total_rows >= 0),
    error_rows   int NOT NULL DEFAULT 0 CHECK (error_rows >= 0),
    errors       jsonb NOT NULL DEFAULT '[]'::jsonb,
    staged_rows  jsonb,
    created_at   timestamptz NOT NULL DEFAULT now(),
    created_by   uuid,
    committed_at timestamptz,
    CONSTRAINT uq_import_batch_period_sha UNIQUE (period_id, sha256),
    CONSTRAINT ck_import_batch_counts CHECK (error_rows <= total_rows)
);

CREATE TABLE volume.period_lock_history (
    id         bigserial PRIMARY KEY,
    period_id  uuid NOT NULL REFERENCES volume.volume_period(id),
    action     text NOT NULL CHECK (action IN ('LOCK','REOPEN','HOLD','RELEASE')),
    lock_seq   int NOT NULL,
    actor_id   uuid,
    reason     text,
    ref_id     uuid,
    at         timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_period_lock_history_period_at
    ON volume.period_lock_history (period_id, at, id);

CREATE UNIQUE INDEX uq_billing_hold_active
    ON volume.billing_hold (period_id, sheet_id)
    WHERE released_at IS NULL;

ALTER TABLE volume.volume_record
    ADD CONSTRAINT fk_volume_record_import_batch
        FOREIGN KEY (import_batch_id) REFERENCES volume.import_batch(id),
    ADD CONSTRAINT ck_volume_record_import_source
        CHECK ((source = 'IMPORT') = (import_batch_id IS NOT NULL));
