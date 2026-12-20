-- tracemap-postgres-schema-snapshot: v1

-- The versioned TraceMap directive is also file-level PostgreSQL format control.
CREATE TABLE app.snapshot_records (
  id bigint,
  archived_at timestamp
);
CREATE INDEX snapshot_records_archived_idx ON app.snapshot_records (archived_at);
CREATE SEQUENCE app.snapshot_sequence;
