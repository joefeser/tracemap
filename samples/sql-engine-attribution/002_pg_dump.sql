-- PostgreSQL database dump
--
-- The active dump header is file-level PostgreSQL format control. Every
-- recognized statement in the file is attributed to PostgreSQL.
CREATE TABLE app.invoices (
  id bigint,
  total numeric(10,2)
);
CREATE UNIQUE INDEX invoices_total_idx ON app.invoices (total);
