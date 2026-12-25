-- STORY-0109, expand: registration no longer knows the display name, which the owner of the mailbox sets after opening
-- the link (OQ-030). The previous release keeps working: it always writes a name.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

-- squawk-ignore ban-drop-not-null: the module Identity is the only reader, and no release reads this column yet.
ALTER TABLE identity.users ALTER COLUMN display_name DROP NOT NULL;

-- Only a completed registration may leave "unverified". This also stops an instance of the previous release that is still
-- running from activating an account without a name and a password.
ALTER TABLE identity.users
  ADD CONSTRAINT users_named_ck CHECK (status = 'unverified' OR display_name IS NOT NULL) NOT VALID;

-- Accounts registered the old way and not verified yet keep the password in identity.credentials until their link is
-- used, which replaces it. The previous release needs it; the contract phase, one release later, deletes what is left.
