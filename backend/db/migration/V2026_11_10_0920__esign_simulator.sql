CREATE SCHEMA IF NOT EXISTS esign_simulator;
CREATE TABLE esign_simulator.envelope(
    id uuid PRIMARY KEY, external_ref uuid NOT NULL UNIQUE, request_hash text NOT NULL,
    payload jsonb NOT NULL, original bytea NOT NULL, signed bytea, status text NOT NULL,
    event_id uuid NOT NULL, occurred_at timestamptz NOT NULL, due_at timestamptz NOT NULL,
    delivered boolean NOT NULL DEFAULT false, callback_attempts int NOT NULL DEFAULT 0
);
CREATE TABLE esign_simulator.config(id int PRIMARY KEY CHECK(id=1), payload jsonb NOT NULL);
INSERT INTO esign_simulator.config VALUES(1,'{"signDelaySeconds":10,"failureRate":0,"sendErrorRate":0,"duplicateWebhookRate":0,"outOfOrder":false,"dropWebhook":false,"badSignatureRate":0}');
UPDATE identity.role SET permissions=array_append(permissions,'ESign.Admin')
WHERE ('ESign.Retry'=ANY(permissions) OR code='ADMIN') AND NOT('ESign.Admin'=ANY(permissions));
