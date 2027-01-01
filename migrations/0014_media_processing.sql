-- STORY-0702, expand. original_deleted_at: when the uploaded file was deleted, because a processed copy has replaced it or
-- it was refused. processed_size_bytes: the size of that copy. processing_timeouts: how often the processing took too long.
-- The previous release does not know the columns and processes nothing.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

ALTER TABLE media.attachments
  ADD COLUMN original_deleted_at timestamptz,
  ADD COLUMN processed_size_bytes bigint,
  ADD COLUMN processing_timeouts int NOT NULL DEFAULT 0;
