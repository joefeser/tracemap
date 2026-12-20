SELECT id, status FROM orders WHERE status = 'open';
DROP TABLE IF EXISTS audit_old;
GRANT SELECT, INSERT ON TABLE orders TO app_writer;
DELETE FROM orders WHERE status = 'archived';
SHOW server_version;
TRUNCATE TABLE staging;
