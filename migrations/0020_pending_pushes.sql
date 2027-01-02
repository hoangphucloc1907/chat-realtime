-- STORY-0802, expand: who has to be looked at for a push, and when (BR-020, INV-41, flow F10). In the database and not in
-- memory, so that waiting survives a restart of the worker and works with two of them. A new table and a column that may be
-- null; the previous release does not notice either.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

CREATE TABLE notification.pending_pushes (
  user_id          uuid NOT NULL,
  conversation_id  uuid NOT NULL,
  -- The next look; null while nothing waits.
  due_at           timestamptz,
  -- A worker looks at it now. After this time another one may: the first has died.
  leased_until     timestamptz,
  -- Everything up to this seq was pushed, or was seen.
  done_seq         bigint NOT NULL DEFAULT 0,
  -- At most one push in 10 s.
  last_push_at     timestamptz,
  -- The newest message that was sent, and the subscriptions that have not got it yet.
  sent_seq         bigint NOT NULL DEFAULT 0,
  missing_on       uuid[] NOT NULL DEFAULT '{}',
  failures         int NOT NULL DEFAULT 0,
  -- The last look. Ten minutes later the row is worth nothing any more: older messages give no push.
  looked_at        timestamptz NOT NULL,
  PRIMARY KEY (user_id, conversation_id)
);
CREATE INDEX pending_pushes_due_idx ON notification.pending_pushes (due_at) WHERE due_at IS NOT NULL;
CREATE INDEX pending_pushes_leased_idx ON notification.pending_pushes (leased_until) WHERE leased_until IS NOT NULL;

GRANT SELECT, INSERT, UPDATE, DELETE ON notification.pending_pushes TO app_rw;
GRANT SELECT ON notification.pending_pushes TO app_readonly;

-- The push service has asked to leave this browser alone until then (429 with Retry-After).
ALTER TABLE notification.push_subscriptions ADD COLUMN retry_at timestamptz;
GRANT SELECT (retry_at) ON notification.push_subscriptions TO app_readonly;
