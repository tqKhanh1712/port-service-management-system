-- A2: approved originals are append-only. No backfill: current data is not an approved historical original.
CREATE TABLE contract.approved_document (
    id                  uuid PRIMARY KEY,
    document_type       text NOT NULL CHECK (document_type IN ('CONTRACT', 'ADDENDUM')),
    document_id         uuid NOT NULL,
    revision            int NOT NULL CHECK (revision > 0),
    snapshot            jsonb NOT NULL CHECK (jsonb_typeof(snapshot) = 'object'),
    snapshot_version    int NOT NULL CHECK (snapshot_version > 0),
    renderer_version    text NOT NULL,
    pdf_bytes           bytea NOT NULL CHECK (octet_length(pdf_bytes) > 0),
    sha256              text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    file_name           text NOT NULL,
    content_type        text NOT NULL CHECK (content_type = 'application/pdf'),
    approved_at         timestamptz NOT NULL,
    CONSTRAINT uq_approved_document_revision UNIQUE (document_type, document_id, revision)
);

CREATE FUNCTION contract.reject_approved_document_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Approved document artifacts cannot be updated or deleted' USING ERRCODE = '23514';
END;
$$;

CREATE TRIGGER approved_document_immutable
    BEFORE UPDATE OR DELETE ON contract.approved_document
    FOR EACH ROW EXECUTE FUNCTION contract.reject_approved_document_change();
