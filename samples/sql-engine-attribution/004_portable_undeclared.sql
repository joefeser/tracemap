-- Portable DDL with no engine evidence. TraceMap keeps the table, column,
-- index and operation evidence on the engine-unknown surface.
CREATE TABLE orders (
  id bigint,
  status text NOT NULL,
  total numeric(10,2)
);
CREATE INDEX orders_status_idx ON orders (status);
ALTER TABLE orders ADD COLUMN archived_at timestamp;
