-- The sidecar attributes only the ordinals it declares.
CREATE TABLE app.audit (id bigint);
CREATE INDEX audit_id_idx ON app.audit (id);
ALTER TABLE app.audit ADD COLUMN note text;
