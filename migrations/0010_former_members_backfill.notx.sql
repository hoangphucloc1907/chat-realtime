-- STORY-0203 part 2, migrate: people who left before 0009. Nothing could change the name or picture of a group until now
-- (STORY-0206), so the current ones are those of the removal. Outside a transaction, because every batch is committed for
-- itself; what is recorded already is skipped, so the script can be repeated.
SET lock_timeout = '2s';
-- For the whole loop, which is one statement.
SET statement_timeout = '15min';

DO $$
DECLARE
  filled int;
BEGIN
  LOOP
    UPDATE messaging.conversation_members m
       SET left_title = c.title, left_avatar_attachment_id = c.avatar_attachment_id
      FROM messaging.conversations c
     WHERE c.id = m.conversation_id
       AND m.left_at_seq IS NOT NULL
       AND (m.conversation_id, m.user_id) IN (
             SELECT f.conversation_id, f.user_id
               FROM messaging.conversation_members f JOIN messaging.conversations g ON g.id = f.conversation_id
              WHERE f.left_at_seq IS NOT NULL AND f.left_title IS NULL AND g.title IS NOT NULL
              LIMIT 5000);
    GET DIAGNOSTICS filled = ROW_COUNT;
    EXIT WHEN filled = 0;
    COMMIT;
    PERFORM pg_sleep(0.1);
  END LOOP;
END $$;
