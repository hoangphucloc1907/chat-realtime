-- STORY-0702, expand: the uploads that the api still has to delete, a handful at any time. Outside a transaction because of
-- CONCURRENTLY. If it was interrupted, an invalid index is left behind, so it is dropped first.
SET lock_timeout = '2s';
SET statement_timeout = '15min';

DROP INDEX CONCURRENTLY IF EXISTS media.attachments_leftover_idx;
CREATE INDEX CONCURRENTLY IF NOT EXISTS attachments_leftover_idx ON media.attachments (id)
  WHERE original_deleted_at IS NULL AND (status = 'rejected' OR processed_object_key IS NOT NULL);
