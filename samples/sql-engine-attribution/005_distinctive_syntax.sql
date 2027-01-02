-- PostgreSQL-distinctive syntax without a declaration. The engine is recorded
-- as an inference on engine-unknown facts; nothing is attributed.
CREATE TYPE app.mood AS ENUM ('ready', 'archived');
CREATE FUNCTION app.archive_batch(batch_size integer)
RETURNS integer
LANGUAGE sql
AS $$ SELECT batch_size $$;
