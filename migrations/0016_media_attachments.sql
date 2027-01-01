-- STORY-0703, expand: when the processed copies of a deleted file were deleted. The previous release does not know the
-- column and deletes no files.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

ALTER TABLE media.attachments ADD COLUMN copies_deleted_at timestamptz;
