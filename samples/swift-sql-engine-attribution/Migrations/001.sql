CREATE TABLE migrations (
  id INTEGER PRIMARY KEY,
  name TEXT NOT NULL
);
INSERT INTO migrations (id, name) VALUES (1, '001_initial');
