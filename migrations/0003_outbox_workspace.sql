-- The CloudEvents extension "workspaceid" (events-catalog §1) needs the workspace of the aggregate.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

ALTER TABLE platform.outbox_events ADD COLUMN workspace_id uuid;
