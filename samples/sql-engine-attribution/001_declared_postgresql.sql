-- Every statement carries a scoped explicit engine declaration, so this file
-- is attributed to PostgreSQL and projected on the PostgreSQL surface.
-- tracemap-sql-context: engine=postgresql
CREATE TABLE app.orders (
  id bigint,
  status text,
  CONSTRAINT orders_pkey PRIMARY KEY (id)
);
-- tracemap-sql-context: engine=postgresql
ALTER TABLE app.orders ADD COLUMN archived_at timestamp;
-- tracemap-sql-context: engine=postgresql
DROP TABLE IF EXISTS app.retired_orders CASCADE;
