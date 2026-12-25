-- Schema messaging (data-model §2.2): conversations, members, messages. Reactions come with their own story.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

CREATE SCHEMA messaging;

CREATE TABLE messaging.conversations (
  id                    uuid PRIMARY KEY,
  workspace_id          uuid NOT NULL,
  kind                  text NOT NULL CHECK (kind IN ('direct', 'group')),
  direct_key            text,
  title                 text CHECK (title IS NULL OR char_length(title) BETWEEN 1 AND 100),
  avatar_attachment_id  uuid,
  created_by            uuid NOT NULL,
  status                text NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'archived')),
  last_seq              bigint NOT NULL DEFAULT 0,
  last_mod_seq          bigint NOT NULL DEFAULT 0,
  membership_version    bigint NOT NULL DEFAULT 0,
  member_count          int NOT NULL DEFAULT 0 CHECK (member_count BETWEEN 0 AND 500),
  last_activity_at      timestamptz NOT NULL DEFAULT now(),
  settings              jsonb NOT NULL DEFAULT '{}',
  created_at            timestamptz NOT NULL DEFAULT now(),
  updated_at            timestamptz NOT NULL DEFAULT now(),
  CHECK ((kind = 'direct') = (direct_key IS NOT NULL))
);
CREATE UNIQUE INDEX conversations_direct_uq ON messaging.conversations (workspace_id, direct_key)
  WHERE direct_key IS NOT NULL;

CREATE TABLE messaging.conversation_members (
  conversation_id     uuid NOT NULL REFERENCES messaging.conversations (id),
  user_id             uuid NOT NULL,
  workspace_id        uuid NOT NULL,
  member_type         text NOT NULL DEFAULT 'user' CHECK (member_type IN ('user', 'bot', 'agent')),
  role                text NOT NULL DEFAULT 'member' CHECK (role IN ('owner', 'admin', 'member')),
  joined_at_seq       bigint NOT NULL,
  left_at_seq         bigint,
  last_delivered_seq  bigint NOT NULL DEFAULT 0,
  last_read_seq       bigint NOT NULL DEFAULT 0,
  muted_until         timestamptz,
  pinned_at           timestamptz,
  archived_at         timestamptz,
  request_state       text NOT NULL DEFAULT 'none'
                      CHECK (request_state IN ('none', 'pending', 'accepted', 'declined')),
  joined_at           timestamptz NOT NULL DEFAULT now(),
  left_at             timestamptz,
  PRIMARY KEY (conversation_id, user_id),
  CHECK (left_at_seq IS NULL OR left_at_seq > joined_at_seq),
  CHECK (last_read_seq <= last_delivered_seq)
);
CREATE INDEX members_user_idx ON messaging.conversation_members (user_id) INCLUDE (conversation_id, left_at_seq);

CREATE TABLE messaging.messages (
  conversation_id  uuid NOT NULL,
  seq              bigint NOT NULL,
  id               uuid NOT NULL,
  workspace_id     uuid NOT NULL,
  sender_id        uuid NOT NULL,
  client_msg_id    uuid,
  type             text NOT NULL,
  content          jsonb,
  fallback         text,
  metadata         jsonb NOT NULL DEFAULT '{}',
  status           text NOT NULL DEFAULT 'completed'
                   CHECK (status IN ('pending', 'streaming', 'completed', 'cancelled', 'failed')),
  reply_to_seq     bigint,
  mod_seq          bigint NOT NULL DEFAULT 0,
  edited_at        timestamptz,
  deleted_at       timestamptz,
  deleted_by       uuid,
  created_at       timestamptz NOT NULL DEFAULT now(),
  -- The two promises of the core: one message per seq (ADR-0007) and per client_msg_id of a sender (ADR-0008).
  PRIMARY KEY (conversation_id, seq),
  UNIQUE (conversation_id, id),
  UNIQUE (conversation_id, sender_id, client_msg_id),
  CHECK (octet_length(content::text) <= 16384),
  CHECK (fallback IS NULL OR char_length(fallback) <= 1000),
  CHECK (octet_length(metadata::text) <= 4096)
);
CREATE INDEX messages_mod_idx ON messaging.messages (conversation_id, mod_seq) WHERE mod_seq > 0;
CREATE INDEX messages_id_idx ON messaging.messages (id);

GRANT USAGE ON SCHEMA messaging TO app_rw, app_readonly;
-- No DELETE: a recalled message stays as a tombstone, so that seq has no gaps (ADR-0007).
GRANT SELECT, INSERT, UPDATE
  ON messaging.conversations, messaging.conversation_members, messaging.messages TO app_rw;
GRANT SELECT ON messaging.conversations, messaging.conversation_members, messaging.messages TO app_readonly;
