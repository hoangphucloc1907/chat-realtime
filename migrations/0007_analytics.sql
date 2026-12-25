-- Schema analytics (data-model §2.6): who wrote in which conversation on which day, without content, for KPI-01.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

CREATE SCHEMA analytics;

CREATE TABLE analytics.conversation_senders (
  day              date NOT NULL,
  conversation_id  uuid NOT NULL,
  sender_id        uuid NOT NULL,
  workspace_id     uuid NOT NULL,
  first_sent_at    timestamptz NOT NULL,
  last_sent_at     timestamptz NOT NULL,
  PRIMARY KEY (day, conversation_id, sender_id),
  -- weekly_active_conversations is exact only because a row never reaches beyond its day in UTC.
  CHECK (first_sent_at <= last_sent_at),
  CHECK (day = (first_sent_at AT TIME ZONE 'UTC')::date AND day = (last_sent_at AT TIME ZONE 'UTC')::date)
);

-- KPI-01 (success-metrics §2) at any moment: conversations in which at least 2 people wrote in the 7 days before it.
-- Both ends of the window lie on different days. So on its first day the last message of a person decides whether they
-- wrote inside the window, on its last day the first one, and in between every row counts.
CREATE FUNCTION analytics.weekly_active_conversations(as_of timestamptz DEFAULT now()) RETURNS bigint
LANGUAGE sql STABLE
RETURN (
  SELECT count(*)
    FROM (
      SELECT conversation_id
        FROM analytics.conversation_senders
       -- Hours, because a day of the session's time zone can have 23 or 25 of them.
       WHERE day BETWEEN ((as_of - interval '168 hours') AT TIME ZONE 'UTC')::date AND (as_of AT TIME ZONE 'UTC')::date
         AND last_sent_at > as_of - interval '168 hours'
         AND first_sent_at <= as_of
       GROUP BY conversation_id
      HAVING count(DISTINCT sender_id) >= 2
    ) AS active
);

GRANT USAGE ON SCHEMA analytics TO app_rw, app_readonly;
-- SELECT, because ON CONFLICT DO UPDATE reads the stored row.
GRANT SELECT, INSERT, UPDATE ON analytics.conversation_senders TO app_rw;
GRANT SELECT ON analytics.conversation_senders TO app_readonly;
REVOKE EXECUTE ON FUNCTION analytics.weekly_active_conversations(timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION analytics.weekly_active_conversations(timestamptz) TO app_readonly;
