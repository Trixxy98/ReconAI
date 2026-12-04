-- Runs once when the Postgres volume is first created. Schema itself is owned by EF Core migrations.
CREATE EXTENSION IF NOT EXISTS vector;
