import { Link, NavLink } from 'react-router';
import { useLocale, useTranslations } from 'use-intl';
import { useInbox, type Conversation } from '../../data/inbox';
import { Button } from '../../shared/ui/Button';
import { VirtualRows, type RowProps } from '../../shared/ui/VirtualRows';
import { countLabel, isMany } from '../../shared/countLabel';
import { useToday } from '../../shared/useToday';
import styles from './ConversationList.module.css';
import { usePreview } from './messageText';
import { useConversationName } from './names';
import { ConversationPicture } from './Picture';
import { timeLabel } from './timeLabel';

export function ConversationList({ scroller }: { scroller: HTMLElement | null }) {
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
      <VirtualRows
        as="ul"
        className={styles.rows}
        rows={listed}
        keyOf={({ id }) => id}
        scroller={scroller}
        estimate={66}
      >
        {(conversation, props, index) => (
          <Row
            key={conversation.id}
            conversation={conversation}
            today={today}
            props={props}
            position={index + 1}
            count={next === null ? listed.length : -1}
          />
        )}
      </VirtualRows>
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

interface RowInfo {
  conversation: Conversation;
  today: number;
  props: RowProps;
  /** For screen readers, because only a part of the list is in the page; -1 when the length is not known. */
  position: number;
  count: number;
}

function Row({ conversation, today, props, position, count }: RowInfo) {
  const t = useTranslations('chat');
  const locale = useLocale();
  const name = useConversationName()(conversation);
  const preview = usePreview(conversation);
  const { id, last_activity_at: at, me } = conversation;
  const unread = me.unread_count;

  return (
    <li {...props} aria-posinset={position} aria-setsize={count}>
      <NavLink to={`/c/${id}`} className={styles.row ?? ''}>
        <ConversationPicture of={conversation} name={name} />
        <span className={styles.name} dir="auto">
          {name}
        </span>{' '}
        <time className={styles.time} dateTime={at}>
          {timeLabel(at, today, locale, t('yesterday'))}
        </time>{' '}
        <span className={styles.preview} data-unread={unread > 0 || undefined} dir="auto">
          {preview}
        </span>
        {unread > 0 && (
          <>
            {' '}
            <span className={styles.count} aria-hidden="true">
              {countLabel(unread)}
            </span>
            <span className={styles.spoken}>
              {isMany(unread) ? t('unreadMany') : t('unread', { count: unread })}
            </span>
          </>
        )}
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
