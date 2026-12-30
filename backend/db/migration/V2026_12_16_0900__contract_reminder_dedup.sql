CREATE SCHEMA IF NOT EXISTS scheduler;

CREATE TABLE scheduler.contract_reminder (
    contract_id uuid NOT NULL,
    effective_to date NOT NULL,
    reminder_threshold smallint NOT NULL CHECK (reminder_threshold IN (7, 15, 30)),
    event_id uuid NOT NULL,
    PRIMARY KEY (contract_id, effective_to, reminder_threshold)
);
