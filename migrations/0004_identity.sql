-- Schema identity (data-model §2.1): workspaces, users, credentials, verification tokens. Devices and sessions come with
-- sign-in (STORY-0102), the privacy tables with their own stories.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

-- The operators of citext are found through search_path, which roles.sql sets for app_rw. Without it PostgreSQL would
-- silently compare e-mail addresses as text, that is, case-sensitively.
CREATE SCHEMA extensions;
CREATE EXTENSION citext WITH SCHEMA extensions;
GRANT USAGE ON SCHEMA extensions TO app_rw, app_readonly;

CREATE SCHEMA identity;

CREATE TABLE identity.workspaces (
  id          uuid PRIMARY KEY,
  slug        text NOT NULL UNIQUE,
  name        text NOT NULL,
  created_at  timestamptz NOT NULL DEFAULT now()
);
-- The only workspace of Phase 1.
INSERT INTO identity.workspaces (id, slug, name)
VALUES ('00000000-0000-7000-8000-000000000001', 'default', 'Default');

CREATE TABLE identity.users (
  id                     uuid PRIMARY KEY,
  workspace_id           uuid NOT NULL REFERENCES identity.workspaces (id),
  kind                   text NOT NULL DEFAULT 'user' CHECK (kind IN ('user', 'bot', 'agent')),
  status                 text NOT NULL
                         CHECK (status IN ('unverified', 'active', 'locked', 'pending_deletion', 'deleted')),
  platform_role          text NOT NULL DEFAULT 'none' CHECK (platform_role IN ('none', 'admin')),
  email                  extensions.citext,
  email_verified_at      timestamptz,
  username               extensions.citext CHECK (username::text ~ '^[a-z0-9_][a-z0-9_.]{1,30}[a-z0-9_]$'),
  username_changed_at    timestamptz,
  display_name           text NOT NULL CHECK (char_length(display_name) BETWEEN 1 AND 64),
  avatar_attachment_id   uuid,
  locale                 text NOT NULL DEFAULT 'vi' CHECK (locale IN ('vi', 'en')),
  presence_hidden        boolean NOT NULL DEFAULT false,
  push_preview_enabled   boolean NOT NULL DEFAULT true,
  locked_reason          text,
  deletion_requested_at  timestamptz,
  deleted_at             timestamptz,
  created_at             timestamptz NOT NULL DEFAULT now(),
  updated_at             timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX users_email_uq ON identity.users (workspace_id, email) WHERE email IS NOT NULL;
CREATE UNIQUE INDEX users_username_uq ON identity.users (workspace_id, username) WHERE username IS NOT NULL;
CREATE INDEX users_unverified_idx ON identity.users (created_at) WHERE status = 'unverified';
CREATE INDEX users_pending_deletion_idx ON identity.users (deletion_requested_at) WHERE status = 'pending_deletion';

CREATE TABLE identity.credentials (
  user_id               uuid PRIMARY KEY REFERENCES identity.users (id) ON DELETE CASCADE,
  password_hash         text NOT NULL,
  password_changed_at   timestamptz NOT NULL,
  totp_secret_enc       bytea,
  totp_enabled_at       timestamptz,
  failed_login_count    int NOT NULL DEFAULT 0,
  last_failed_login_at  timestamptz
);

CREATE TABLE identity.verification_tokens (
  id          uuid PRIMARY KEY,
  user_id     uuid NOT NULL REFERENCES identity.users (id) ON DELETE CASCADE,
  purpose     text NOT NULL CHECK (purpose IN ('email_verify', 'password_reset')),
  token_hash  bytea NOT NULL UNIQUE CHECK (octet_length(token_hash) = 32),
  expires_at  timestamptz NOT NULL,
  used_at     timestamptz,
  created_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX verification_tokens_user_idx ON identity.verification_tokens (user_id);

GRANT USAGE ON SCHEMA identity TO app_rw, app_readonly;
GRANT SELECT ON identity.workspaces TO app_rw;
GRANT SELECT, INSERT, UPDATE ON identity.users, identity.credentials, identity.verification_tokens TO app_rw;
-- Not credentials (data-model §2.5).
GRANT SELECT ON identity.workspaces, identity.users, identity.verification_tokens TO app_readonly;
