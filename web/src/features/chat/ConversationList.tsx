import { Link, NavLink } from 'react-router';
import { useLocale, useTranslations } from 'use-intl';
import { useInbox, type Conversation } from '../../data/inbox';
import { Button } from '../../shared/ui/Button';
import { useToday } from '../../shared/useToday';
import styles from './ConversationList.module.css';
import { useLastMessage } from './lastMessage';
import { useConversationName } from './names';
import { ConversationPicture } from './Picture';
import { timeLabel } from './timeLabel';

/**
 * Without unread counts: until STORY-0501 the server does not learn what was read, so they would only grow.
 */
export function ConversationList() {
  const t = useTranslations('chat');
  const { all, listed, next, problem, isLoadingMore, load, loadMore } = useInbox();

  const today = useToday();

  if (all === null) {
    return problem === null ? <Loading /> : <LoadFailed retry={load} />;
  }

  return (
    <>
      <p className={styles.status} role="status">
        {problem !== null && t('updateFailed')}
      </p>
      {listed.length === 0 && next === null && (
        <div className={styles.message}>
          <p>{t('empty')}</p>
          <Link to="/new" className={styles.first}>
            {t('new')}
          </Link>
        </div>
      )}
      <ul className={styles.rows}>
        {listed.map((conversation) => (
          <Row key={conversation.id} conversation={conversation} today={today} />
        ))}
      </ul>
      {next !== null && (
        <div className={styles.more}>
          <Button
            type="button"
            variant="secondary"
            busy={isLoadingMore}
            onClick={() => void loadMore()}
          >
            {isLoadingMore ? t('loadingMore') : t('more')}
          </Button>
        </div>
      )}
    </>
  );
}

function Row({ conversation, today }: { conversation: Conversation; today: number }) {
  const t = useTranslations('chat');
  const locale = useLocale();
  const name = useConversationName()(conversation);
  const preview = useLastMessage()(conversation);
  const { id, last_activity_at: at } = conversation;

  return (
    <li className={styles.item}>
      <NavLink to={`/c/${id}`} className={styles.row ?? ''}>
        <ConversationPicture of={conversation} name={name} />
        <span className={styles.name} dir="auto">
          {name}
        </span>{' '}
        <time className={styles.time} dateTime={at}>
          {timeLabel(at, today, locale, t('yesterday'))}
        </time>{' '}
        <span className={styles.preview} dir="auto">
          {preview}
        </span>
      </NavLink>
    </li>
  );
}

/** Also in the place of a conversation: on a phone the list is not on screen then. */
export function LoadFailed({ retry }: { retry: () => Promise<void> }) {
  const t = useTranslations('chat');
  return (
    <div className={styles.message}>
      <p role="alert">{t('loadFailed')}</p>
      <Button type="button" variant="secondary" onClick={() => void retry()}>
        {t('retry')}
      </Button>
    </div>
  );
}

function Loading() {
  const t = useTranslations('chat');
  return (
    <div role="status" aria-label={t('loading')}>
      {[1, 2, 3, 4, 5].map((row) => (
        <div key={row} className={styles.row} aria-hidden="true">
          <span className={styles.blankPicture} />
          <span className={styles.blankName} />
          <span className={styles.blankPreview} />
        </div>
      ))}
    </div>
  );
}
