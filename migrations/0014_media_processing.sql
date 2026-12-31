-- STORY-0702, expand: when the uploaded file of an attachment was deleted, because a processed copy has replaced it or it
-- was refused. The previous release does not know the column and deletes no originals.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

ALTER TABLE media.attachments ADD COLUMN original_deleted_at timestamptz;
