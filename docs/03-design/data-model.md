---
title: "Data model"
status: approved
related:
  - ./domain-model.md
  - ./contracts/openapi.yaml
  - ../04-decisions/ADR-0006-message-storage.md
  - ../04-decisions/ADR-0007-ids-and-ordering.md
  - ../04-decisions/ADR-0022-data-retention-deletion.md
  - ../05-security-privacy/data-inventory-and-retention.md
---

# Data model

## Purpose & audience

| | |
|---|---|
| **What this document covers** | The storage specification: ERD, illustrative PostgreSQL DDL, indexes, constraints, the key structure in Redis/Valkey, partitioning, retention and the plan for uninterrupted migrations. |
| **Who reads it** | Backend engineers; migration reviewers; authors of integration tests. |
| **When to update** | Every migration that changes the schema must update this file in the same PR. |

**Conventions:** PostgreSQL 18; one schema per module; UUIDv7 primary keys generated in the application (`Guid.CreateVersion7()`); every `timestamptz` stores UTC; plural, `snake_case` table names; every business table has `workspace_id`. The DDL below is **illustrative**; the source of truth is the folder [migrations/](../../migrations/) (ADR-0020). So far it contains `platform` (section 2.4), `messaging` without `reactions` (section 2.2), and `workspaces`, `users`, `credentials` and `verification_tokens` of `identity` (section 2.1), and `analytics` (section 2.6).

## 1. ERD

```mermaid
erDiagram
    WORKSPACES ||--o{ USERS : has
    USERS ||--|| CREDENTIALS : has
    USERS ||--o{ DEVICES : owns
    USERS ||--o{ SESSIONS : has
    DEVICES ||--o{ SESSIONS : "signs in"
    USERS ||--o{ VERIFICATION_TOKENS : has
    USERS ||--o{ PRIVACY_REQUESTS : files
    WORKSPACES ||--o{ CONVERSATIONS : has
    CONVERSATIONS ||--o{ CONVERSATION_MEMBERS : has
    USERS ||--o{ CONVERSATION_MEMBERS : "is"
    CONVERSATIONS ||--o{ MESSAGES : contains
    USERS ||--o{ MESSAGES : sends
    MESSAGES ||--o{ REACTIONS : has
    MESSAGES ||--o{ ATTACHMENTS : "references"
    USERS ||--o{ ATTACHMENTS : uploads
    USERS ||--o{ BLOCKS : "blocks"
    USERS ||--o{ REPORTS : files
    USERS ||--o{ PUSH_SUBSCRIPTIONS : has
    DEVICES ||--o{ PUSH_SUBSCRIPTIONS : "receives on"
    USERS ||--o{ AUDIT_LOGS : "acts in"
```

Cross-schema relationships (e.g. `messaging.messages.sender_id → identity.users.id`) do **not** use DB foreign keys, so that modules can be split (ADR-0002 rule 2); integrity is ensured by the application and events. Foreign keys are used only **within** a schema.

## 2. Illustrative DDL

### 2.1. `identity`

```sql
CREATE SCHEMA extensions;                      -- search_path of app_rw (deploy/postgres/roles.sql)
CREATE EXTENSION citext WITH SCHEMA extensions;
CREATE SCHEMA identity;

CREATE TABLE identity.workspaces (
  id          uuid PRIMARY KEY,
  slug        text NOT NULL UNIQUE,
  name        text NOT NULL,
  created_at  timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE identity.users (
  id                     uuid PRIMARY KEY,
  workspace_id           uuid NOT NULL REFERENCES identity.workspaces(id),
  kind                   text NOT NULL DEFAULT 'user' CHECK (kind IN ('user','bot','agent')),
  status                 text NOT NULL CHECK (status IN ('unverified','active','locked','pending_deletion','deleted')),
  platform_role          text NOT NULL DEFAULT 'none' CHECK (platform_role IN ('none','admin')),   -- never changes (INV-05, ADR-0033)
  chat_user_id           uuid REFERENCES identity.users(id) ON DELETE SET NULL,   -- of an administrator: the chat account of the same person, to hide reports about it (STORY-0909)
  email                  extensions.citext,                 -- NULL after account deletion
  email_verified_at      timestamptz,
  username               extensions.citext CHECK (username::text ~ '^[a-z0-9_][a-z0-9_.]{1,30}[a-z0-9_]$'),
  username_changed_at    timestamptz,
  display_name           text CHECK (char_length(display_name) BETWEEN 1 AND 64),   -- NULL until the registration is completed (F14)
  avatar_attachment_id   uuid,
  locale                 text NOT NULL DEFAULT 'vi' CHECK (locale IN ('vi','en')),
  presence_hidden        boolean NOT NULL DEFAULT false,
  push_preview_enabled   boolean NOT NULL DEFAULT true,
  locked_reason          text,
  deletion_requested_at  timestamptz,
  deleted_at             timestamptz,
  created_at             timestamptz NOT NULL DEFAULT now(),
  updated_at             timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT users_named_ck CHECK (status = 'unverified' OR display_name IS NOT NULL),
  CONSTRAINT users_admin_ck CHECK (CASE platform_role WHEN 'admin' THEN username IS NULL ELSE chat_user_id IS NULL END)   -- STORY-0909
);
CREATE UNIQUE INDEX users_email_uq    ON identity.users (workspace_id, email)    WHERE email IS NOT NULL;
CREATE UNIQUE INDEX users_username_uq ON identity.users (workspace_id, username) WHERE username IS NOT NULL;
CREATE INDEX users_unverified_idx ON identity.users (created_at) WHERE status = 'unverified';
CREATE INDEX users_pending_deletion_idx ON identity.users (deletion_requested_at) WHERE status = 'pending_deletion';

CREATE TABLE identity.credentials (              -- no row until the registration is completed (F14)
  user_id              uuid PRIMARY KEY REFERENCES identity.users(id) ON DELETE CASCADE,
  password_hash        text NOT NULL,          -- Argon2id, PHC format
  password_changed_at  timestamptz NOT NULL,
  totp_secret_enc      bytea,                  -- encrypted with the application key
  totp_enabled_at      timestamptz,
  totp_last_step       bigint,                 -- time step of the last accepted code: each works once (STORY-0909)
  failed_login_count   int NOT NULL DEFAULT 0,  -- not used (F01)
  last_failed_login_at timestamptz
);

CREATE TABLE identity.admin_setups (             -- links that create-admin and reset-admin have printed (STORY-0909)
  user_id     uuid PRIMARY KEY REFERENCES identity.users(id) ON DELETE CASCADE,   -- the newest link replaces the one before
  token_hash  bytea NOT NULL UNIQUE CHECK (octet_length(token_hash) = 32),        -- SHA-256; the row goes with the first code
  expires_at  timestamptz NOT NULL              -- +1 hour
);

CREATE TABLE identity.devices (
  id            uuid PRIMARY KEY,
  user_id       uuid NOT NULL REFERENCES identity.users(id) ON DELETE CASCADE,
  name          text NOT NULL,                 -- "Chrome on Windows"
  platform      text NOT NULL DEFAULT 'web',
  created_at    timestamptz NOT NULL DEFAULT now(),
  last_seen_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX devices_user_idx ON identity.devices (user_id);

CREATE TABLE identity.sessions (
  id                           uuid PRIMARY KEY,
  user_id                      uuid NOT NULL REFERENCES identity.users(id) ON DELETE CASCADE,
  device_id                    uuid NOT NULL REFERENCES identity.devices(id) ON DELETE CASCADE,
  refresh_family_hash          bytea NOT NULL CHECK (octet_length(refresh_family_hash) = 32),  -- SHA-256 of the part all tokens of the session share: finds the session for any of them (ADR-0030)
  refresh_token_hash           bytea NOT NULL CHECK (octet_length(refresh_token_hash) = 32),   -- SHA-256 of the current token
  refresh_issued_at            timestamptz NOT NULL DEFAULT now(),                             -- of the current token
  previous_refresh_token_hash  bytea CHECK (octet_length(previous_refresh_token_hash) = 32),   -- accepted for 10 s after refresh_issued_at
  refresh_token_sealed         bytea,                                                          -- the current token, encrypted with a key derived from the previous one
  amr                          text[] NOT NULL DEFAULT '{pwd}',
  otp_at                       timestamptz,            -- the last code entered in this session (BR-027, STORY-0909)
  admin_seen_at                timestamptz,            -- the last use of the administration (BR-027, STORY-0909)
  ip_last                      inet,
  user_agent                   text,
  created_at                   timestamptz NOT NULL DEFAULT now(),
  last_seen_at                 timestamptz NOT NULL DEFAULT now(),
  idle_expires_at              timestamptz NOT NULL,   -- +30 days, sliding (BR-026)
  absolute_expires_at          timestamptz NOT NULL,   -- +90 days; of administrators +24 hours
  revoked_at                   timestamptz,
  revoke_reason                text CHECK (revoke_reason IN ('logout','remote_logout','password_changed','reuse_detected','account_locked','account_deleted','limit_exceeded','expired')),   -- limit_exceeded: BR-026, also for a new sign-in on the same device
  CONSTRAINT sessions_sealed_ck CHECK ((previous_refresh_token_hash IS NULL) = (refresh_token_sealed IS NULL))
);
-- Whoever changes the password, suspends or deletes the account MUST lock the row of identity.users before reading
-- or revoking sessions; signing in takes the same lock, so no session is created with what was valid before.
CREATE UNIQUE INDEX sessions_refresh_family_uq ON identity.sessions (refresh_family_hash);
CREATE INDEX sessions_user_active_idx ON identity.sessions (user_id) WHERE revoked_at IS NULL;

CREATE TABLE identity.verification_tokens (
  id          uuid PRIMARY KEY,
  user_id     uuid NOT NULL REFERENCES identity.users(id) ON DELETE CASCADE,
  purpose     text NOT NULL CHECK (purpose IN ('email_verify','password_reset')),
  token_hash  bytea NOT NULL UNIQUE CHECK (octet_length(token_hash) = 32),   -- SHA-256
  expires_at  timestamptz NOT NULL,
  used_at     timestamptz,
  created_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX verification_tokens_user_idx ON identity.verification_tokens (user_id);

CREATE TABLE identity.username_holds (          -- BR-001: given up, and not available to others yet (F14)
  workspace_id  uuid NOT NULL REFERENCES identity.workspaces(id),
  username      extensions.citext NOT NULL,
  user_id       uuid NOT NULL REFERENCES identity.users(id) ON DELETE CASCADE,   -- who gave it up
  held_until    timestamptz NOT NULL,          -- +30 days
  PRIMARY KEY (workspace_id, username)
);
CREATE INDEX username_holds_user_idx ON identity.username_holds (user_id);
-- Whoever gives a username to somebody MUST write identity.users first and look for a hold afterwards, in the same
-- transaction; the other way round misses a hold that is being created at that moment.

CREATE TABLE identity.privacy_requests (
  id             uuid PRIMARY KEY,
  user_id        uuid NOT NULL,                -- kept after the user is deleted, as proof of execution
  kind           text NOT NULL CHECK (kind IN ('export','erase')),
  status         text NOT NULL CHECK (status IN ('queued','running','completed','cancelled','failed')),
  progress       jsonb NOT NULL DEFAULT '{}',  -- state per module
  export_object_key text,
  requested_at   timestamptz NOT NULL DEFAULT now(),
  due_at         timestamptz NOT NULL,
  completed_at   timestamptz
);
CREATE UNIQUE INDEX privacy_requests_active_uq ON identity.privacy_requests (user_id, kind)
  WHERE status IN ('queued','running');

CREATE TABLE identity.erasure_log (            -- IDs only; replayed after restoring a backup (ADR-0022)
  user_id    uuid PRIMARY KEY,
  erased_at  timestamptz NOT NULL
);
```

### 2.2. `messaging`

```sql
CREATE SCHEMA messaging;

CREATE TABLE messaging.conversations (
  id                  uuid PRIMARY KEY,
  workspace_id        uuid NOT NULL,
  kind                text NOT NULL CHECK (kind IN ('direct','group')),
  direct_key          text,          -- "{smaller uuid}:{larger uuid}" for direct (INV-14, RV-010)
  title               text CHECK (title IS NULL OR char_length(title) BETWEEN 1 AND 100),
  avatar_attachment_id uuid,
  created_by          uuid NOT NULL,
  status              text NOT NULL DEFAULT 'active' CHECK (status IN ('active','archived')),
  last_seq            bigint NOT NULL DEFAULT 0,
  last_mod_seq        bigint NOT NULL DEFAULT 0,
  membership_version  bigint NOT NULL DEFAULT 0,
  member_count        int NOT NULL DEFAULT 0 CHECK (member_count BETWEEN 0 AND 500),
  last_activity_at    timestamptz NOT NULL DEFAULT now(),
  settings            jsonb NOT NULL DEFAULT '{}',   -- rate_limits, agent_budget (reserved)
  created_at          timestamptz NOT NULL DEFAULT now(),
  updated_at          timestamptz NOT NULL DEFAULT now(),
  CHECK ((kind = 'direct') = (direct_key IS NOT NULL))
);
CREATE UNIQUE INDEX conversations_direct_uq ON messaging.conversations (workspace_id, direct_key)
  WHERE direct_key IS NOT NULL;

CREATE TABLE messaging.conversation_members (
  conversation_id     uuid NOT NULL REFERENCES messaging.conversations(id),
  user_id             uuid NOT NULL,
  workspace_id        uuid NOT NULL,
  member_type         text NOT NULL DEFAULT 'user' CHECK (member_type IN ('user','bot','agent')),
  role                text NOT NULL DEFAULT 'member' CHECK (role IN ('owner','admin','member')),
  joined_at_seq       bigint NOT NULL,
  left_at_seq         bigint,
  last_delivered_seq  bigint NOT NULL DEFAULT 0,
  last_read_seq       bigint NOT NULL DEFAULT 0,
  muted_until         timestamptz,                -- 'infinity' = muted until turned back on
  pinned_at           timestamptz,
  archived_at         timestamptz,
  settings_version    bigint NOT NULL DEFAULT 0,  -- counts changes of the three above (F18, realtime-protocol §7)
  request_state       text NOT NULL DEFAULT 'none' CHECK (request_state IN ('none','pending','accepted','declined')),
  joined_at           timestamptz NOT NULL DEFAULT now(),
  left_at             timestamptz,
  left_title          text,                       -- name and picture of the group when the person left (BR-008);
  left_avatar_attachment_id uuid,                 -- only meaningful while left_at_seq is set
  PRIMARY KEY (conversation_id, user_id),
  CHECK (left_at_seq IS NULL OR left_at_seq > joined_at_seq),
  CHECK (last_read_seq <= last_delivered_seq)
);
CREATE INDEX members_user_idx ON messaging.conversation_members (user_id) INCLUDE (conversation_id, left_at_seq);
-- The number of pins per person (BR-029) is checked in the application.

CREATE TABLE messaging.messages (
  conversation_id  uuid   NOT NULL,
  seq              bigint NOT NULL,
  id               uuid   NOT NULL,
  workspace_id     uuid   NOT NULL,
  sender_id        uuid   NOT NULL,
  client_msg_id    uuid,                         -- NULL for system messages
  type             text   NOT NULL,
  content          jsonb,                        -- NULL when recalled
  fallback         text,                         -- NULL when recalled
  metadata         jsonb  NOT NULL DEFAULT '{}',
  status           text   NOT NULL DEFAULT 'completed'
                   CHECK (status IN ('pending','streaming','completed','cancelled','failed')),
  reply_to_seq     bigint,                       -- the prompt's "reply_to" field, stored by seq
  mod_seq          bigint NOT NULL DEFAULT 0,
  edited_at        timestamptz,
  deleted_at       timestamptz,
  deleted_by       uuid,
  deleted_by_role  text CHECK (deleted_by_role IN ('sender','admin','platform')),  -- platform: after a report (BR-011, STORY-0311)
  created_at       timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (conversation_id, seq),
  UNIQUE (conversation_id, id),
  UNIQUE (conversation_id, sender_id, client_msg_id),
  CHECK (octet_length(content::text) <= 16384),
  CHECK (fallback IS NULL OR char_length(fallback) <= 1000),
  CHECK (octet_length(metadata::text) <= 4096)
);
CREATE INDEX messages_mod_idx ON messaging.messages (conversation_id, mod_seq) WHERE mod_seq > 0;
CREATE INDEX messages_id_idx  ON messaging.messages (id);          -- lookup by id (reports, replies)
CREATE INDEX messages_attachment_idx ON messaging.messages ((content #>> '{0,attachment_id}'), id)
  WHERE type IN ('media', 'file');                                 -- which message names a file (F09)

CREATE TABLE messaging.reactions (
  conversation_id  uuid   NOT NULL,
  message_seq      bigint NOT NULL,
  user_id          uuid   NOT NULL,
  emoji            text   NOT NULL CHECK (char_length(emoji) BETWEEN 1 AND 16),
  created_at       timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (conversation_id, message_seq, user_id, emoji),
  FOREIGN KEY (conversation_id, message_seq) REFERENCES messaging.messages (conversation_id, seq)
);
```

**Hot path statements (sending a message)** — illustrating ADR-0007:

```sql
BEGIN;
UPDATE messaging.conversations
   SET last_seq = last_seq + 1, last_activity_at = now(), updated_at = now()
 WHERE id = $conversation_id AND status = 'active'
RETURNING last_seq, membership_version;          -- locks the conversation row

SELECT joined_at_seq, left_at_seq, request_state
  FROM messaging.conversation_members
 WHERE conversation_id = $conversation_id AND user_id = $sender_id;   -- window open?

INSERT INTO messaging.messages (conversation_id, seq, id, workspace_id, sender_id, client_msg_id,
                                type, content, fallback, metadata, reply_to_seq)
VALUES (...)
ON CONFLICT (conversation_id, sender_id, client_msg_id) DO NOTHING
RETURNING seq;
-- No row returned → duplicate: ROLLBACK (gives the seq back), read the old message, return 200.

UPDATE messaging.conversation_members
   SET last_read_seq = $seq, last_delivered_seq = GREATEST(last_delivered_seq, $seq)
 WHERE conversation_id = $conversation_id AND user_id = $sender_id;

INSERT INTO platform.outbox_events (...) VALUES (...);   -- message.created
COMMIT;
```

**Changing the members (F18)** takes the same lock: `SELECT … FROM messaging.conversations … FOR NO KEY UPDATE`, then a second statement reads the members, so it sees what the previous holder of the lock has committed. The same `UPDATE` as above allocates the `seq` of the system message and also changes `membership_version` and `member_count`. Somebody who is added gets `joined_at_seq = seq − 1` and the same value for both read pointers; somebody who goes gets `left_at_seq = seq` and, in `left_title` and `left_avatar_attachment_id`, a copy of the name and picture at that moment, which the inbox and `membership.changed` show them from then on (`BR-008`). A person has one row per conversation: being added again opens a new window in it, clears that copy, resets `role` to `member` and keeps `muted_until`, `pinned_at` and `archived_at`. When `member_count` becomes 0, the same `UPDATE` sets `status` to `archived` (`BR-007`); whoever waits for the lock looks for `status = 'active'` and finds nothing. A change of roles takes the same lock and allocation with an unchanged `member_count`; for a transfer one `UPDATE` changes both rows, so no moment has two owners or none.

**Read pointers (F06):** the worker writes a batch of reports with one `UPDATE`. A CTE first locks the rows of the members in the order of `(conversation_id, user_id)` and limits each `seq` with `LEAST(seq, last_seq, left_at_seq)`; the `UPDATE` takes `GREATEST` of old and new and touches only rows that move. It does not lock the conversation, so it never holds up the allocation of a `seq`; sending and changes of the members lock the same rows of members for a moment. `lock_timeout` is 500 ms, below `deadlock_timeout`.

A duplicate resend is detected with `ON CONFLICT DO NOTHING` followed by `ROLLBACK`, so the `last_seq` counter rolls back: no gaps (`INV-10`). Duplicates can be checked beforehand with a `SELECT` on the unique index to avoid locking the conversation row for resends (an optional optimisation).

### 2.3. `media`, `notification`, `trust`, `presence`, `search`

```sql
CREATE SCHEMA media;
CREATE TABLE media.attachments (
  id                     uuid PRIMARY KEY,
  workspace_id           uuid NOT NULL,
  uploader_id            uuid NOT NULL,
  purpose                text NOT NULL CHECK (purpose IN ('message','avatar','group_avatar')),
  status                 text NOT NULL CHECK (status IN ('pending','uploaded','processing','ready','rejected','deleted')),
  original_name          text NOT NULL CHECK (char_length(original_name) <= 255),
  declared_mime          text NOT NULL,
  detected_mime          text,
  size_bytes             bigint NOT NULL CHECK (size_bytes BETWEEN 1 AND 26214400),   -- 25 MB
  sha256                 bytea,
  object_key             text NOT NULL UNIQUE,      -- incoming/{workspace}/{random}, after the check {workspace}/{random} (F09)
  processed_object_key   text,                      -- bucket media: {workspace}/{id}/image; NULL for a file that is no picture
  thumbnail_object_key   text,                      -- bucket media: {workspace}/{id}/thumbnail (WebP, one still frame)
  width                  int,                       -- of a picture as it is shown; set at the check, corrected by the processing
  height                 int,
  scan_status            text NOT NULL DEFAULT 'not_scanned' CHECK (scan_status IN ('not_scanned','clean','infected')),
  conversation_id        uuid,
  message_seq            bigint,
  reject_reason          text,
  created_at             timestamptz NOT NULL DEFAULT now(),
  uploaded_at            timestamptz,
  ready_at               timestamptz,
  bound_at               timestamptz,
  deleted_at             timestamptz,
  original_deleted_at    timestamptz,               -- the upload is gone: refused, or replaced by the processed copy (F09)
  copies_deleted_at      timestamptz,               -- the processed copies of a deleted file are gone (F09)
  processed_size_bytes   bigint,                    -- of the processed copy; size_bytes is that of the upload
  processing_timeouts    int NOT NULL DEFAULT 0, -- refused after three
  CHECK ((conversation_id IS NULL) = (message_seq IS NULL))
);
CREATE INDEX attachments_unbound_idx ON media.attachments (created_at)
  WHERE bound_at IS NULL AND status IN ('pending','uploaded','processing','ready');
CREATE INDEX attachments_message_idx ON media.attachments (conversation_id, message_seq);
CREATE INDEX attachments_uploader_idx ON media.attachments (uploader_id);
CREATE INDEX attachments_unused_upload_idx ON media.attachments (id)
  WHERE original_deleted_at IS NULL AND (status IN ('rejected', 'deleted') OR processed_object_key IS NOT NULL);
CREATE INDEX attachments_unused_copies_idx ON media.attachments (id)
  WHERE copies_deleted_at IS NULL AND status = 'deleted';

CREATE SCHEMA notification;
CREATE TABLE notification.push_subscriptions (
  id               uuid PRIMARY KEY,
  user_id          uuid NOT NULL,
  device_id        uuid NOT NULL,
  session_id       uuid NOT NULL,            -- stored or confirmed it last; its end deletes the row (EVT-004)
  provider         text NOT NULL DEFAULT 'webpush' CHECK (provider IN ('webpush','fcm','apns')),
  endpoint         text NOT NULL UNIQUE CHECK (char_length(endpoint) <= 2048),  -- host on the allowlist (INV-40)
  p256dh           text NOT NULL,
  auth             text NOT NULL,
  created_at       timestamptz NOT NULL DEFAULT now(),
  confirmed_at     timestamptz NOT NULL DEFAULT now(),  -- whenever the app starts; of more than 10 the oldest goes
  last_success_at  timestamptz,
  failure_count    int NOT NULL DEFAULT 0,
  retry_at         timestamptz               -- the push service wants nothing for it before (Retry-After)
);
CREATE INDEX push_user_idx ON notification.push_subscriptions (user_id);
CREATE INDEX push_session_idx ON notification.push_subscriptions (session_id);
-- app_readonly does not see endpoint, p256dh and auth.

-- Who has to be looked at for a push, and when (BR-020, INV-41, flow F10). Deleted 10 minutes after the last look.
CREATE TABLE notification.pending_pushes (
  user_id          uuid NOT NULL,
  conversation_id  uuid NOT NULL,
  due_at           timestamptz,              -- the next look; NULL while nothing waits
  leased_until     timestamptz,              -- a worker looks at it now; afterwards another one may
  done_seq         bigint NOT NULL DEFAULT 0, -- up to here everything was pushed or seen
  last_push_at     timestamptz,              -- at most one push in 10 s
  sent_seq         bigint NOT NULL DEFAULT 0, -- the newest message that was sent
  missing_on       uuid[] NOT NULL DEFAULT '{}', -- the subscriptions that have not got it yet
  failures         int NOT NULL DEFAULT 0,
  looked_at        timestamptz NOT NULL,
  PRIMARY KEY (user_id, conversation_id)
);
CREATE INDEX pending_pushes_due_idx ON notification.pending_pushes (due_at) WHERE due_at IS NOT NULL;
CREATE INDEX pending_pushes_leased_idx ON notification.pending_pushes (leased_until) WHERE leased_until IS NOT NULL;

CREATE SCHEMA trust;
CREATE TABLE trust.blocks (
  blocker_id  uuid NOT NULL,
  blocked_id  uuid NOT NULL,
  created_at  timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (blocker_id, blocked_id),
  CHECK (blocker_id <> blocked_id)
);
CREATE INDEX blocks_blocked_idx ON trust.blocks (blocked_id);

CREATE TABLE trust.reports (
  id               uuid PRIMARY KEY,
  workspace_id     uuid NOT NULL,
  reporter_id      uuid,                       -- NULL after the reporter deletes their account
  target_user_id   uuid NOT NULL,
  conversation_id  uuid,
  message_seq      bigint,
  reason           text NOT NULL CHECK (reason IN ('spam','harassment','illegal','other')),
  note             text CHECK (char_length(note) <= 1000),
  snapshot         jsonb NOT NULL,              -- reported message + ≤ 20 preceding messages; no messages without message_seq (BR-023)
  status           text NOT NULL DEFAULT 'open' CHECK (status IN ('open','actioned','dismissed')),
  action           text CHECK (action IN ('none','message_removed','user_locked')),
  handled_by       uuid,
  decision_id      uuid,                        -- the same for reports that were decided together
  decision_note    text CHECK (char_length(decision_note) <= 1000),  -- note of the administrator, or the reason of a suspension
  handled_at       timestamptz,
  created_at       timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX reports_queue_idx ON trust.reports (status, created_at);
CREATE INDEX reports_target_idx ON trust.reports (target_user_id, status);
CREATE INDEX reports_reporter_idx ON trust.reports (reporter_id, created_at);  -- limit of BR-023

CREATE SCHEMA presence;
CREATE TABLE presence.last_seen (
  user_id       uuid PRIMARY KEY,
  last_seen_at  timestamptz NOT NULL  -- never written while the person hides (BR-016)
);

CREATE SCHEMA search;   -- FR-100, STORY-1101
CREATE EXTENSION IF NOT EXISTS btree_gin;
CREATE TABLE search.message_index (
  conversation_id  uuid NOT NULL,
  seq              bigint NOT NULL,
  workspace_id     uuid NOT NULL,
  sender_id        uuid NOT NULL,
  words            tsvector NOT NULL,           -- the words of the text blocks as they were typed
  words_plain      tsvector NOT NULL,           -- the same words without diacritics
  created_at       timestamptz NOT NULL,
  PRIMARY KEY (conversation_id, seq)
);
CREATE INDEX message_index_words_idx ON search.message_index USING gin (conversation_id, words);
CREATE INDEX message_index_plain_idx ON search.message_index USING gin (conversation_id, words_plain);
```

Vietnamese search with/without diacritics (`FR-100`) follows the asymmetric search of [Unicode UTS #10 §11.2](https://www.unicode.org/reports/tr10/#Asymmetric_Search), with one addition of our own: a word with diacritics also finds the one typed without any, listed last.

| Word in the query | Looks in | Order |
|---|---|---|
| without diacritics, "hop" | `words_plain` for "hop" | newest first |
| with diacritics, "họp" | `words` for "họp" | first, newest first |
| | `words` for "hop", which finds only what was typed without | after those, newest first |

One column without diacritics is not enough: it cannot tell "họp" from "hợp" (trial of 2027-01-02). The consumer splits the text into words itself (letters and digits after NFC, in lower case) and writes them with the `simple` configuration, because the parser of PostgreSQL keeps an address in one piece and PostgreSQL has no Vietnamese dictionary. The query and the marks in the web client use the same rule, with shared test cases. The last word of a query is a prefix (`:*`), quotes become `<->`. `conversation_id` is in the indexes, because every query is limited to the conversations of the user; in the trial (600,000 generated messages, one user, warm cache) the newest 20 of a conversation took 4-11 ms. That is not the target size: STORY-1101 measures again and may choose other indexes. Messages from before the index are added by a job in small batches that can be stopped and resumed. Later engines come through the `SearchIndex` port.

### 2.4. `platform`

```sql
CREATE SCHEMA platform;

CREATE TABLE platform.outbox_events (
  id              uuid PRIMARY KEY,             -- also the CloudEvents id
  aggregate_type  text NOT NULL,
  aggregate_id    uuid NOT NULL,
  type            text NOT NULL,                -- chatcore.messaging.message.created.v1
  stream          text NOT NULL,                -- events:messaging
  payload         jsonb NOT NULL,               -- data of the CloudEvent
  workspace_id    uuid,                         -- CloudEvents extension "workspaceid"
  traceparent     text,
  occurred_at     timestamptz NOT NULL DEFAULT now(),
  published_at    timestamptz
);
CREATE INDEX outbox_unpublished_idx ON platform.outbox_events (id) WHERE published_at IS NULL;
CREATE INDEX outbox_published_idx   ON platform.outbox_events (published_at) WHERE published_at IS NOT NULL;

CREATE TABLE platform.system_settings (       -- a single row
  id          boolean PRIMARY KEY DEFAULT true CHECK (id),
  data_epoch  int NOT NULL DEFAULT 1           -- incremented when restoring from a backup (RB-07)
);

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
  request_hash   bytea NOT NULL,               -- same key with a different body → 422
  status_code    int,
  response_body  jsonb,
  created_at     timestamptz NOT NULL DEFAULT now(),
  expires_at     timestamptz NOT NULL,         -- +24 hours
  PRIMARY KEY (user_id, key)
);

CREATE TABLE platform.audit_logs (
  id           uuid PRIMARY KEY,
  workspace_id uuid NOT NULL,
  actor_id     uuid,                            -- NULL = system
  actor_type   text NOT NULL CHECK (actor_type IN ('user','admin','system')),
  action       text NOT NULL,                   -- auth.login.succeeded, conversation.member.removed, admin.user.locked...
  target_type  text,
  target_id    uuid,
  ip           inet,
  user_agent   text,
  metadata     jsonb NOT NULL DEFAULT '{}',     -- IDs, numbers, flags and enum members only (AuditDetails)
  occurred_at  timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX audit_actor_idx  ON platform.audit_logs (actor_id, occurred_at);
CREATE INDEX audit_target_idx ON platform.audit_logs (target_type, target_id, occurred_at);
-- Append-only: the application role has no UPDATE/DELETE rights; only the maintenance role deletes by retention period.
REVOKE UPDATE, DELETE ON platform.audit_logs FROM app_rw;
```

### 2.5. Database roles (least privilege)

| Role | Used by | Rights |
|---|---|---|
| `app_migrator` | Migration pipeline | DDL on all schemas |
| `app_rw` | Role `api`, `worker` | DML on the business schemas; `INSERT`, `SELECT` on `platform.audit_logs` |
| `app_maintenance` | Retention jobs | `DELETE` by retention period on `audit_logs`, `outbox_events` |
| `app_readonly` | Debugging | `SELECT` except `identity.credentials` |

The roles come from [deploy/postgres/roles.sql](../../deploy/postgres/roles.sql); each migration grants the rights on the tables it creates. `app_maintenance` and `app_readonly` have no login yet: the superuser enters them with `SET ROLE`. A retention job that needs `app_maintenance` adds its login and secret.

`app_rw` has `search_path = extensions` and nothing else in it, for the operators of `citext`. Without it, PostgreSQL compares a `citext` column as `text`, that is, case-sensitively and without an error. Tables are always named with their schema.

The `gateway` role has no database credentials (ADR-0004, 0021).

### 2.6. `analytics`

```sql
CREATE SCHEMA analytics;

CREATE TABLE analytics.conversation_senders (    -- one row per person, conversation and day (UTC) with a message
  day              date NOT NULL,
  conversation_id  uuid NOT NULL,
  sender_id        uuid NOT NULL,                -- member_type = user only
  workspace_id     uuid NOT NULL,
  first_sent_at    timestamptz NOT NULL,
  last_sent_at     timestamptz NOT NULL,
  PRIMARY KEY (day, conversation_id, sender_id),
  CHECK (first_sent_at <= last_sent_at),
  CHECK (day = (first_sent_at AT TIME ZONE 'UTC')::date AND day = (last_sent_at AT TIME ZONE 'UTC')::date)
);

-- KPI-01 at any moment; callable by app_readonly:
SELECT analytics.weekly_active_conversations();                          -- now
SELECT analytics.weekly_active_conversations('2026-12-25T00:00:00Z');    -- at an earlier time
```

The consumer `analytics` fills the table from `message.created.v1`. It keeps the earliest and the latest time of a day, so copies of an event and any order give the same rows. The two times are enough for an exact 7-day window: its ends lie on different days, so on the first day only `last_sent_at` decides, on the last day only `first_sent_at`, and in between every row counts.

## 3. Mapping to the prompt's minimum table list

| Prompt | Table | Notes |
|---|---|---|
| `workspaces`, `users`, `sessions`, `devices` | `identity.*` | `users.kind` for bots/agents |
| `conversations (settings)` | `messaging.conversations` | Adds `last_seq`, `last_mod_seq`, `membership_version`, `direct_key` |
| `conversation_members (member_type, role, joined_at_seq, last_delivered_seq, last_read_seq, muted_until)` | `messaging.conversation_members` | Adds `left_at_seq`, `request_state`, `pinned_at`, `archived_at`, `settings_version` |
| `messages (id, conversation_id, seq, sender_id, client_msg_id, type, content, status, metadata, reply_to, edited_at, deleted_at, created_at)` | `messaging.messages` | `reply_to` is stored as `reply_to_seq`; adds `fallback`, `mod_seq`; primary key `(conversation_id, seq)`; `UNIQUE(conversation_id, sender_id, client_msg_id)` (ADR-0008). In `content` the block with a file is the first one and has next to `attachment_id` what is known about the file (`info`); answers and frames have that as `attachments[]` instead (F09) |
| `attachments`, `reactions`, `blocks`, `reports`, `push_subscriptions`, `outbox_events`, `audit_logs` | as above | |

## 4. Redis/Valkey

No data exists only in Redis/Valkey without being rebuildable (principle 1, architecture §4), except the unprocessed `cmd:receipts` stream (if lost, the client sends again at the next read).

| Key | Type | TTL | Written by | Read by | Contents |
|---|---|---|---|---|---|
| `rt:ticket:{sha256(ticket)}` | string | 30 s | api | gateway (`GETDEL`) | `user_id|session_id|device_id|workspace_id|session_expires_at` (Unix s). Hashed, because names of keys appear in errors and in the slow log |
| `rt:gw:{gateway_id}` | stream | `MAXLEN ~ 100000`; 10 minutes, refreshed by its gateway, so the stream of a dead one disappears without a cleanup job (ADR-0005 §8) | api, worker | gateway | Delivery entry: `targets` (device IDs), `payload` (frame), `traceparent`, `received_at` (Unix ms; empty when an old message is delivered again, and for receipts), optionally `capability` (only for connections that have it). Control entry (F16): `control` = `close_session`, `session_id`, `traceparent` |
| `rt:gw:{gateway_id}:alive` | string | 30 s | gateway | api, worker | Liveness key (ADR-0005 §8) |
| `rt:route:{user_id}` | hash | 120 s, refreshed | gateway | api, worker | `device_id → gateway_id|connection_id|expires_epoch` |
| `rt:session:{session_id}` | set | 120 s, refreshed every 20 s | gateway | worker (`realtime-control`) | IDs of the gateways with a connection of the session (F16) |
| `presence:{user_id}` | sorted set | 60 s | gateway | gateway | The open connections of a person: `connection_id` → the time (Unix ms) at which it ends without another sign of life. A set instead of the one value `online`, so that several devices and gateways can neither overwrite nor delete each other (F08) |
| `presence:state:{user_id}` | hash | 7 days (`ASSUMPTION`) | gateway, worker | gateway | `status` (`online`, `offline`) and `at`: what others were told, and when; `last`: "last seen" as told with `offline`; `seen`: the last sign of life; `saved`: when that was handed over for PostgreSQL; `hides`: written by the worker while the person hides, and then `last` is not kept. All times in Unix ms |
| `presence:due` | sorted set | none; a person leaves it when they are offline and nothing waits | gateway | gateway | `user_id` → the time at which a gateway has to look at them again: a connection ends, or a change may be told (F08) |
| `presence:unsaved` | hash | none; emptied by the worker | gateway | worker | `user_id` → "last seen" that is not in `presence.last_seen` yet |
| `presence:active:{user_id}` | hash | 6 minutes for each device, longer than a message gives a push | gateway | worker (`IPresenceQuery`, for Notification) | `device_id` → when the page was visible last on this device, in Unix ms by the clock of the gateway. A later time is never replaced by an earlier one, and the end of a connection changes nothing. The rule of 30 s (`BR-020`) is in `PresenceRules` alone |
| `presence:hidden:{user_id}` | string | 10 minutes | worker | gateway | `1` when nobody may see this person, nor they anybody (`BR-016`), otherwise `0`. Missing: not known |
| `presence:acl-version:{user_id}` | string | 1 hour | worker | worker | Raised whenever something about the rights of this person is forgotten, so that an answer looked up before that is not stored (F08) |
| `presence:asked` | set | none; emptied by the worker | gateway | worker | `viewer:{user_id}` or `person:{user_id}`: whose `user:shares` and `presence:hidden`, or whose `presence:hidden` and "last seen", a gateway has not found |
| `ch:presence:{user_id}` | Pub/Sub | — | gateway, worker | gateway | Empty message: something about this person is different. What it is, the gateway reads together with the rights of each viewer |
| `ch:presence-acl` | Pub/Sub | — | worker | gateway | User IDs, separated by commas: whom these people may see has changed |
| `ch:typing:{conversation_id}` | Pub/Sub | — | gateway | gateway | Typing signals |
| `conv:members:{conversation_id}` | hash | 1 hour | api | api | `version` (the `membership_version`), `members` (JSON array with the user IDs of the current members at that version). Used only for messages that were stored with the same version, for which these are exactly the recipients (`RV-006`); everything else reads PostgreSQL |
| `user:shares:{user_id}` | set | 10 minutes | worker (`presence-acl`) | gateway | IDs of the people whose status this person may see: those who share a conversation now (`BR-016`), later without blocked ones (`BR-018`), and `-`, so that it also exists for nobody. Missing: not known, neither yes nor no (F08) |
| `auth:revoked:{session_id}` | string | 960 s: the longest lifetime of an access token that can be configured (15 minutes), 30 s of clock tolerance, 30 s margin | api, worker | api, gateway | Revoked session (ADR-0013); without Valkey the api reads `sessions.revoked_at` |
| `rl:{scope}:{id}` | hash | per window | api, gateway | api, gateway | Token bucket (`BR-025`): `tokens`, `at` (clock of Valkey, ms). The ID is a user or conversation ID, a hash of the typed account name (also with a device ID or an address after it), or an IP address (IPv6: the /64 network) |
| `events:{context}` | stream | 24 hours (`ASSUMPTION`) once every consumer group has confirmed the entry, 7 days at most; the consumers trim every 10 s (ADR-0032) | worker (relay) | worker (consumer group) | CloudEvents |
| `events:dlq:{consumer}` | stream | 30 days | worker | operator | Failed events: `event`, `stream`, `entry_id`, `attempts`, `error` (exception type only) |
| `cmd:receipts` | stream | Until applied: the worker deletes an entry together with its acknowledgement; `MAXLEN ~ 1000000` while no worker runs | gateway, api | worker (consumer group `receipts`) | `user_id`, `device_id`, `conversation_id`, `delivered_seq`, `read_seq`, `at` (when it was received); at least one of the two pointers |
| `fanout:done:{conversation_id}:{seq}` | string | 60 s | api, worker (FanoutRepair) | worker (FanoutRepair) | "Fanned out" mark |
| `system:data_epoch` | string | none | api (at startup, read from `platform.system_settings`) | gateway | `data_epoch` for `hello_ok` (the gateway does not access the DB) |

Valkey has AOF enabled (`appendfsync everysec`) in the demo profile so that streams survive a restart (ADR-0023).

## 5. Partitioning

| Table | Trigger threshold | Strategy |
|---|---|---|
| `messaging.messages` | > 200 million rows or indexes exceeding memory (ADR-0006) | `PARTITION BY HASH (conversation_id)`, 32 partitions (`ASSUMPTION`). Every unique index already contains `conversation_id` |
| `messaging.reactions` | Together with `messages` | Same partition key |
| `platform.outbox_events` | > 10 million retained rows | `PARTITION BY RANGE (occurred_at)` by day; drop partitions instead of `DELETE` |
| `platform.audit_logs` | > 50 million rows | `PARTITION BY RANGE (occurred_at)` by month |

Moving to partitions: create a new partitioned table, dual-write, backfill in batches, and rename in one short transaction (following the expand → migrate → contract process in section 7).

## 6. Retention

Retention periods come from ADR-0022 and [data-inventory-and-retention.md](../05-security-privacy/data-inventory-and-retention.md). Cleanup jobs run in the `worker` role, in batches of 1,000 rows, off-peak.

| Data | Deletion condition | Method |
|---|---|---|
| Unverified `identity.users` | `created_at` > 7 days | Hard delete |
| `identity.sessions` | `revoked_at` or expired > 30 days | Hard delete |
| `identity.verification_tokens` | `expires_at` > 1 day | Hard delete |
| `identity.username_holds` | `held_until` | Delete; until then an expired row is only ignored |
| Unattached `media.attachments` | `created_at` > 24 hours | Delete the object, then mark as `deleted` (ADR-0012) |
| `messaging.*` of `archived` groups without members | 90 days | Hard delete messages, reactions, files |
| Published `platform.outbox_events` | `published_at` > 7 days; see the note below | Delete |
| `platform.processed_events` | 30 days | Delete |
| `platform.idempotency_keys` | `expires_at` | Delete |
| `platform.audit_logs` | 1 year | Deleted by `app_maintenance` |
| `trust.reports` | 1 year after closing | Delete |
| Copies of reported pictures, `media` bucket, `evidence/{report_id}/` | 30 days after closing (`ASSUMPTION`) | Delete the objects (STORY-0902) |
| `analytics.conversation_senders` | `day` > 35 days | Delete |
| Data export packages (`exports/`) | 7 days | Bucket lifecycle rule |

**Outbox cleanup (STORY-1003):** every takeover of the relay renews `published_at` of the last 10 s (ADR-0027). While a system is started again and again without new events, `published_at` alone never expires the last ones, and a replay after the `processed_events` row is gone (30 days) would run their consumers again. The job therefore also needs a limit on `occurred_at` that is well below 30 days, and must not delete events before the relay of this start has replayed them.

## 7. Uninterrupted migrations

| Phase | Contents | Example: moving `muted_until` to a separate settings table |
|---|---|---|
| **Expand** | Add the new structure, compatible with the old code | Create the new table; the old code does not know about it |
| **Migrate** | New code writes both, backfill in batches, read from the new one | Release N: dual writes; backfill job |
| **Contract** | Remove the old structure when no old code remains (≥ 1 release later) | Release N+1: drop the old column |

**Rules (MUST), checked in migration review:**
1. `SET lock_timeout = '2s'` and a `statement_timeout` for every migration.
2. Indexes: `CREATE INDEX CONCURRENTLY` (outside a transaction).
3. New columns: allow `NULL` or have a constant `DEFAULT`; no varying `DEFAULT` (e.g. `now()` on large tables before PostgreSQL 11 — fine in PostgreSQL 18, but still avoid a `DEFAULT` that calls a volatile function).
4. New constraints: `NOT VALID` first, `VALIDATE CONSTRAINT` later.
5. Do not rename a column or change its type directly: add a new column + dual writes.
6. Backfill in batches of ≤ 5,000 rows, with pauses, and rerunnable.
7. Migrations are numbered, forward-only SQL scripts; there are no "down" scripts (ADR-0020).

**Files and tools:** `migrations/NNNN_name.sql`, one sequence for all modules, applied by `src/ChatCore.Migrator` (DbUp) as `app_migrator` and recorded in `platform.schema_migrations`. Each script runs in its own transaction; one that cannot, because of `CREATE INDEX CONCURRENTLY`, is named `NNNN_name.notx.sql` and must be safe to repeat. A script that has been applied is not edited: the tool would not run it again. `node scripts/check-migrations.mjs` checks names, numbers and rules 1–5 (with Squawk); rule 6 is for reviewers. An intended exception, such as dropping a column in the contract phase, has the comment `-- squawk-ignore <rule>` and the reason above the statement.

**Open contract step (STORY-0109):** since `0005_password_after_verification.sql` nothing stores a password for an unverified account. Rows written by the registration before it are replaced when the link is used. One release later, a migration deletes the rest: `DELETE FROM identity.credentials` for users with the status `unverified`.

**Open contract step (STORY-0203):** since `0010_former_members.sql` a removal records the name and picture of the group, and `0011_former_members_backfill.notx.sql` has filled them for people who left before. An api of the previous release that still runs during the deployment records nothing; for such a row (`left_at_seq` set, `left_title` empty, although every group has a name) the inbox shows the current name and picture. That is correct as long as nothing can change them. STORY-0206 therefore repeats the backfill in its migration and removes this case from `PostgreSqlInboxStore`, before it makes the first change possible.

**Deploying STORY-0109:** update the worker first, then all instances of the api together, not side by side (blue-green). A previous api would ignore the password that the owner of the mailbox submits and activate an account registered before with the password stored then; a previous worker answers a request for another link with the old notice. After a rollback, accounts registered by the new release cannot be completed (`users_named_ck` refuses them, the answer is `500`) until it is back. No environment ran the previous release when this was written.

## Recommendations & future extensions

1. Integration tests for the hot path statements with 50 concurrent transactions into one conversation, checking `INV-10` (no gaps) and `INV-19` (no duplicates).
2. Enable `pg_stat_statements` from M0 to have data for FM-08 and FM-10.
3. Phase 2: a separate `agents` schema (`agent_runs`, `agent_steps`, `action_requests`), adding no columns to `messaging` beyond `metadata`.

## Open questions

No new questions. `OQ-018` is closed in [domain-model.md](./domain-model.md).
