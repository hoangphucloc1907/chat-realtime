-- STORY-0203 part 2, expand: the name and picture of a group at the moment somebody leaves it (BR-008, data-model §2.2).
SET lock_timeout = '2s';
SET statement_timeout = '30s';

-- Only meaningful while left_at_seq is set. The previous release does not fill them, and leaves old values when it adds
-- somebody again, so no constraint connects them.
ALTER TABLE messaging.conversation_members
  ADD COLUMN left_title text,
  ADD COLUMN left_avatar_attachment_id uuid;
