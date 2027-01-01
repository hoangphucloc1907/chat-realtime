-- STORY-0703, expand: objects that are to be deleted, a handful at any time, and the messages that name a file. Outside a
-- transaction because of CONCURRENTLY. If it was interrupted, an invalid index is left behind, so each is dropped first.
SET lock_timeout = '2s';
SET statement_timeout = '15min';

DROP INDEX CONCURRENTLY IF EXISTS media.attachments_unused_upload_idx;
CREATE INDEX CONCURRENTLY IF NOT EXISTS attachments_unused_upload_idx ON media.attachments (id)
  WHERE original_deleted_at IS NULL AND (status IN ('rejected', 'deleted') OR processed_object_key IS NOT NULL);
-- It took the place of this one, which does not have the deleted files.
DROP INDEX CONCURRENTLY IF EXISTS media.attachments_leftover_idx;

DROP INDEX CONCURRENTLY IF EXISTS media.attachments_unused_copies_idx;
CREATE INDEX CONCURRENTLY IF NOT EXISTS attachments_unused_copies_idx ON media.attachments (id)
  WHERE copies_deleted_at IS NULL AND status = 'deleted';

DROP INDEX CONCURRENTLY IF EXISTS messaging.messages_attachment_idx;
CREATE INDEX CONCURRENTLY IF NOT EXISTS messages_attachment_idx ON messaging.messages ((content #>> '{0,attachment_id}'), id)
  WHERE type IN ('media', 'file');
