-- STORY-0102, expand: devices and sessions (data-model §2.1, ADR-0013 §3 and §4, ADR-0030). Only new tables, so the previous
-- release does not notice them. 0007 belongs to STORY-0308.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

CREATE TABLE identity.devices (
  id            uuid PRIMARY KEY,
  user_id       uuid NOT NULL REFERENCES identity.users (id) ON DELETE CASCADE,
  name          text NOT NULL,
  platform      text NOT NULL DEFAULT 'web',
  created_at    timestamptz NOT NULL DEFAULT now(),
  last_seen_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX devices_user_idx ON identity.devices (user_id);

CREATE TABLE identity.sessions (
  id                           uuid PRIMARY KEY,
  user_id                      uuid NOT NULL REFERENCES identity.users (id) ON DELETE CASCADE,
  device_id                    uuid NOT NULL REFERENCES identity.devices (id) ON DELETE CASCADE,
  -- SHA-256 of the part that all refresh tokens of the session share. It finds the session, whichever token is presented,
  -- so a replaced token is recognised without a list of all of them.
  refresh_family_hash          bytea NOT NULL CHECK (octet_length(refresh_family_hash) = 32),
  refresh_token_hash           bytea NOT NULL CHECK (octet_length(refresh_token_hash) = 32),
  refresh_issued_at            timestamptz NOT NULL DEFAULT now(),
  -- The replaced token is accepted for a short time after refresh_issued_at and answered with the current one, which is
  -- stored encrypted with a key that only the replaced token yields.
  previous_refresh_token_hash  bytea CHECK (octet_length(previous_refresh_token_hash) = 32),
  refresh_token_sealed         bytea,
  amr                          text[] NOT NULL DEFAULT '{pwd}',
  ip_last                      inet,
  user_agent                   text,
  created_at                   timestamptz NOT NULL DEFAULT now(),
  last_seen_at                 timestamptz NOT NULL DEFAULT now(),
  idle_expires_at              timestamptz NOT NULL,
  absolute_expires_at          timestamptz NOT NULL,
  revoked_at                   timestamptz,
  revoke_reason                text CHECK (revoke_reason IN ('logout', 'remote_logout', 'password_changed', 'reuse_detected',
                                                             'account_locked', 'account_deleted', 'limit_exceeded', 'expired')),
  CONSTRAINT sessions_sealed_ck CHECK ((previous_refresh_token_hash IS NULL) = (refresh_token_sealed IS NULL))
);
CREATE UNIQUE INDEX sessions_refresh_family_uq ON identity.sessions (refresh_family_hash);
CREATE INDEX sessions_user_active_idx ON identity.sessions (user_id) WHERE revoked_at IS NULL;

GRANT SELECT, INSERT, UPDATE ON identity.devices, identity.sessions TO app_rw;
GRANT SELECT ON identity.devices, identity.sessions TO app_readonly;
