-- Schema platform (data-model §2.4): outbox, consumer deduplication, idempotency keys, audit log, settings.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

-- The migration tool has already created the schema for its own table, platform.schema_migrations.
CREATE SCHEMA IF NOT EXISTS platform;

CREATE TABLE platform.outbox_events (
  id              uuid PRIMARY KEY,
  aggregate_type  text NOT NULL,
  aggregate_id    uuid NOT NULL,
  type            text NOT NULL,
  stream          text NOT NULL,
  payload         jsonb NOT NULL,
  traceparent     text,
  occurred_at     timestamptz NOT NULL DEFAULT now(),
  published_at    timestamptz
);
CREATE INDEX outbox_unpublished_idx ON platform.outbox_events (id) WHERE published_at IS NULL;
CREATE INDEX outbox_published_idx ON platform.outbox_events (published_at) WHERE published_at IS NOT NULL;

CREATE TABLE platform.system_settings (
  id          boolean PRIMARY KEY DEFAULT true CHECK (id),
  data_epoch  int NOT NULL DEFAULT 1
);
INSERT INTO platform.system_settings DEFAULT VALUES;

CREATE TABLE platform.processed_events (
  consumer      text NOT NULL,
  event_id      uuid NOT NULL,
  processed_at  timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (consumer, event_id)
);

CREATE TABLE platform.idempotency_keys (
  user_id        uuid NOT NULL,
  key            text NOT NULL CHECK (char_length(key) BETWEEN 8 AND 128),
  method_path    text NOT NULL,
  request_hash   bytea NOT NULL,
  status_code    int,
  response_body  jsonb,
  created_at     timestamptz NOT NULL DEFAULT now(),
  expires_at     timestamptz NOT NULL,
  PRIMARY KEY (user_id, key)
);

CREATE TABLE platform.audit_logs (
  id            uuid PRIMARY KEY,
  workspace_id  uuid NOT NULL,
  actor_id      uuid,
  actor_type    text NOT NULL CHECK (actor_type IN ('user', 'admin', 'system')),
  action        text NOT NULL,
  target_type   text,
  target_id     uuid,
  ip            inet,
  user_agent    text,
  metadata      jsonb NOT NULL DEFAULT '{}',
  occurred_at   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX audit_actor_idx ON platform.audit_logs (actor_id, occurred_at);
CREATE INDEX audit_target_idx ON platform.audit_logs (target_type, target_id, occurred_at);

-- Rights per table, not for the whole schema: a new table is out of reach until its migration grants access.
GRANT USAGE ON SCHEMA platform TO app_rw, app_maintenance, app_readonly;
GRANT SELECT, INSERT, UPDATE, DELETE
  ON platform.outbox_events, platform.processed_events, platform.idempotency_keys TO app_rw;
GRANT SELECT ON platform.system_settings TO app_rw;
-- Append-only for the application (SEC-130).
GRANT SELECT, INSERT ON platform.audit_logs TO app_rw;
GRANT SELECT, DELETE ON platform.audit_logs, platform.outbox_events TO app_maintenance;
GRANT SELECT
  ON platform.outbox_events, platform.processed_events, platform.idempotency_keys, platform.system_settings,
     platform.audit_logs, platform.schema_migrations
  TO app_readonly;
