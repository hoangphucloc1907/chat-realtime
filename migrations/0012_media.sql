-- STORY-0701, expand: files that users upload (data-model §3, ADR-0012). Only new objects; the previous release does not
-- know them. The columns for processed copies and for the message are filled by STORY-0702 and STORY-0703.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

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
  object_key             text NOT NULL UNIQUE,      -- uploads/{workspace}/{random}
  processed_object_key   text,
  thumbnail_object_key   text,
  width                  int,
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
  CHECK ((conversation_id IS NULL) = (message_seq IS NULL))
);
CREATE INDEX attachments_unbound_idx ON media.attachments (created_at)
  WHERE bound_at IS NULL AND status IN ('pending','uploaded','processing','ready');
CREATE INDEX attachments_message_idx ON media.attachments (conversation_id, message_seq);
CREATE INDEX attachments_uploader_idx ON media.attachments (uploader_id);

GRANT USAGE ON SCHEMA media TO app_rw, app_readonly;
GRANT SELECT, INSERT, UPDATE ON media.attachments TO app_rw;
GRANT SELECT ON media.attachments TO app_readonly;
