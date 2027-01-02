-- STORY-0801, expand: where the browsers of a person receive notifications (data-model §3, FR-080). Only new objects, so the
-- previous release does not notice them.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

CREATE SCHEMA notification;
CREATE TABLE notification.push_subscriptions (
  id               uuid PRIMARY KEY,
  user_id          uuid NOT NULL,
  device_id        uuid NOT NULL,
  -- The session that stored or confirmed it last. When it ends, the subscription is deleted (EVT-004).
  session_id       uuid NOT NULL,
  provider         text NOT NULL DEFAULT 'webpush' CHECK (provider IN ('webpush', 'fcm', 'apns')),
  -- One browser has one address, so it belongs to one person: whoever stored it last.
  endpoint         text NOT NULL UNIQUE CHECK (char_length(endpoint) <= 2048),
  p256dh           text NOT NULL,
  auth             text NOT NULL,
  created_at       timestamptz NOT NULL DEFAULT now(),
  -- The client confirms it whenever the app starts; the one confirmed longest ago makes room for another.
  confirmed_at     timestamptz NOT NULL DEFAULT now(),
  last_success_at  timestamptz,
  failure_count    int NOT NULL DEFAULT 0
);
CREATE INDEX push_user_idx ON notification.push_subscriptions (user_id);
CREATE INDEX push_session_idx ON notification.push_subscriptions (session_id);

GRANT USAGE ON SCHEMA notification TO app_rw, app_readonly;
GRANT SELECT, INSERT, UPDATE, DELETE ON notification.push_subscriptions TO app_rw;
-- Without endpoint and keys: whoever knows an endpoint can recognise the browser by it.
GRANT SELECT (id, user_id, device_id, session_id, provider, created_at, confirmed_at, last_success_at, failure_count)
  ON notification.push_subscriptions TO app_readonly;
