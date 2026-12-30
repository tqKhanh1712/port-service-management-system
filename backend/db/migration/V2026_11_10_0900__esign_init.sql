CREATE SCHEMA IF NOT EXISTS esign;

CREATE TABLE esign.signing_session (
    id                       uuid PRIMARY KEY,
    document_type            text NOT NULL,
    document_id              uuid NOT NULL,
    provider                 text NOT NULL,
    envelope_id              text,
    status                   text NOT NULL DEFAULT 'PENDING_SEND',
    file_id                  uuid NOT NULL,          -- attachment/MinIO object của PDF gửi ký
    file_sha256              char(64) NOT NULL,
    signed_file_id           uuid,
    signed_file_sha256       char(64),
    attempt                  int  NOT NULL DEFAULT 0,
    next_attempt_at          timestamptz NOT NULL DEFAULT now(),
    last_provider_update_at  timestamptz,
    last_error               text,
    last_error_at            timestamptz,
    expires_at               timestamptz NOT NULL,
    cancelled_by             uuid,
    created_at               timestamptz NOT NULL DEFAULT now(),
    created_by               uuid NOT NULL,
    updated_at               timestamptz NOT NULL DEFAULT now(),
    version                  bigint NOT NULL DEFAULT 0,
    CONSTRAINT ck_ss_status CHECK (status IN ('PENDING_SEND','SENDING','PENDING_MANUAL_RETRY','IN_PROGRESS',
                                              'SIGNED','FAILED','CANCELLED','EXPIRED')),
    CONSTRAINT ck_ss_envelope CHECK (status IN ('PENDING_SEND','SENDING','PENDING_MANUAL_RETRY','CANCELLED')
                                     OR envelope_id IS NOT NULL),
    CONSTRAINT ck_ss_signed CHECK (status <> 'SIGNED' OR signed_file_sha256 IS NOT NULL),
    CONSTRAINT ck_ss_attempt CHECK (attempt >= 0)
);

-- Một document chỉ có 1 phiên đang hoạt động (consumer trùng không tạo đôi)
CREATE UNIQUE INDEX uq_ss_one_active_per_doc ON esign.signing_session (document_type, document_id)
    WHERE status IN ('PENDING_SEND','SENDING','PENDING_MANUAL_RETRY','IN_PROGRESS');
CREATE UNIQUE INDEX uq_ss_envelope ON esign.signing_session (provider, envelope_id) WHERE envelope_id IS NOT NULL;
CREATE INDEX ix_ss_due   ON esign.signing_session (next_attempt_at) WHERE status = 'PENDING_SEND';
CREATE INDEX ix_ss_stale ON esign.signing_session (last_provider_update_at) WHERE status = 'IN_PROGRESS';
CREATE INDEX ix_ss_doc   ON esign.signing_session (document_type, document_id, created_at DESC);

CREATE TABLE esign.signing_signer (
    session_id    uuid NOT NULL REFERENCES esign.signing_session(id) ON DELETE CASCADE,
    signer_order  int  NOT NULL,
    user_id       uuid NOT NULL,
    name          text NOT NULL,
    email         text NOT NULL,
    PRIMARY KEY (session_id, signer_order)
);

CREATE TABLE esign.signing_event_log (
    id                bigserial PRIMARY KEY,
    session_id        uuid NOT NULL REFERENCES esign.signing_session(id),
    source            text NOT NULL CHECK (source IN ('SYSTEM','SENDER','WEBHOOK','RECONCILER','USER')),
    provider_event_id text,
    from_status       text,
    to_status         text,
    applied           boolean NOT NULL,          -- false = bị bỏ qua do out-of-order/terminal
    payload           jsonb,
    at                timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_sel_session ON esign.signing_event_log (session_id, at);

-- APR-06: idempotent theo provider event id
CREATE TABLE esign.webhook_inbox (
    provider           text NOT NULL,
    provider_event_id  text NOT NULL,
    received_at        timestamptz NOT NULL DEFAULT now(),
    result             text NOT NULL,             -- APPLIED | IGNORED_STALE | UNKNOWN_ENVELOPE
    PRIMARY KEY (provider, provider_event_id)
);
