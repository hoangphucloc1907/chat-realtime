-- Schema presence (data-model §2.3): when people were last seen (ADR-0011). Whether they are online is only in Valkey.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

CREATE SCHEMA presence;

CREATE TABLE presence.last_seen (
  user_id       uuid PRIMARY KEY,
  last_seen_at  timestamptz NOT NULL
);

GRANT USAGE ON SCHEMA presence TO app_rw, app_readonly;
-- SELECT, because ON CONFLICT DO UPDATE reads the stored row.
GRANT SELECT, INSERT, UPDATE ON presence.last_seen TO app_rw;
GRANT SELECT ON presence.last_seen TO app_readonly;
