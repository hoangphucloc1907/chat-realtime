-- STORY-0212, expand: counts the changes of somebody's own settings of a conversation (muted, later pinned and archived), so
-- that a device knows which of two states is the newer one. A constant default, so no row is written. The previous release
-- does not read it.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

ALTER TABLE messaging.conversation_members ADD COLUMN settings_version bigint NOT NULL DEFAULT 0;
