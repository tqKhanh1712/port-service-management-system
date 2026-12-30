-- F09-D01 OPEN: no cross-module recipient FK or cascade until F01 approval.
-- F09-D02..D08 remain OPEN: no inactive-user filtering, retention/purge,
-- replay policy, manual producer, content policy or business deduplication here.
-- source_event_id = Shared EventMetadata.EventId, NOT event_publication.id.
CREATE SCHEMA IF NOT EXISTS notification;
CREATE TABLE notification.notification (
    id uuid PRIMARY KEY,
    recipient_user_id uuid NOT NULL,
    source_event_id uuid NOT NULL,
    type text NOT NULL,
    title text NOT NULL,
    body text NOT NULL,
    link text,
    created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    read_at timestamptz,
    CONSTRAINT uq_notification_recipient_event_type
        UNIQUE (recipient_user_id, source_event_id, type)
);
CREATE INDEX ix_notification_recipient_time
    ON notification.notification (recipient_user_id, created_at DESC, id DESC);
CREATE INDEX ix_notification_unread
    ON notification.notification (recipient_user_id, created_at DESC, id DESC)
    WHERE read_at IS NULL;
