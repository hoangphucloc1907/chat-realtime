-- STORY-0105, expand: usernames that were given up, held for 30 days before somebody else can use them (BR-001). Only a new
-- table; the previous release does not know it, so it neither creates nor respects holds.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

CREATE TABLE identity.username_holds (
  workspace_id  uuid NOT NULL REFERENCES identity.workspaces (id),
  username      extensions.citext NOT NULL,
  -- Who gave it up, and may take it back.
  user_id       uuid NOT NULL REFERENCES identity.users (id) ON DELETE CASCADE,
  held_until    timestamptz NOT NULL,
  PRIMARY KEY (workspace_id, username)
);
CREATE INDEX username_holds_user_idx ON identity.username_holds (user_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON identity.username_holds TO app_rw;
GRANT SELECT ON identity.username_holds TO app_readonly;
