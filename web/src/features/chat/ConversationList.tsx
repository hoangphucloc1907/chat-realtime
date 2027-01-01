import { useLayoutEffect, useRef, type RefObject } from 'react';
import { NavLink } from 'react-router';
import { useLocale, useTranslations } from 'use-intl';
import { useInbox, type Conversation } from '../../data/inbox';
import { useIsMuted } from '../../data/muting';
import { usePresence } from '../../data/presence';
import { Button, ButtonLink } from '../../shared/ui/Button';
import { Icon } from '../../shared/ui/Icon';
import { VirtualRows, type RowProps } from '../../shared/ui/VirtualRows';
import { countLabel, isMany } from '../../shared/countLabel';
import { useToday } from '../../shared/useToday';
import styles from './ConversationList.module.css';
import { usePreview } from './messageText';
import { useConversationName } from './names';
import { ConversationPicture } from './Picture';
import { timeLabel } from './timeLabel';

interface ConversationListProps {
  scroller: HTMLElement | null;
  /** On a phone the list is still there while a conversation is open, but nobody sees it. */
  isShown: boolean;
}

export function ConversationList({ scroller, isShown }: ConversationListProps) {
  const t = useTranslations('chat');
  const { all, listed, next, problem, isLoadingMore, load, loadMore } = useInbox();

  const today = useToday();
  const lastSelected = useRef<number | null>(null);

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
          <div className={styles.first}>
            <ButtonLink to="/new">{t('new')}</ButtonLink>
          </div>
        </div>
      )}
      <VirtualRows
        as="ul"
        className={styles.rows}
        rows={listed}
        keyOf={({ id }) => id}
        scroller={scroller}
        estimate={64}
      >
        {(conversation, props, index) => (
          <Row
            key={conversation.id}
            conversation={conversation}
            isShown={isShown}
            today={today}
            lastSelected={lastSelected}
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
  isShown: boolean;
  today: number;
  /** Where in the list the open conversation was, in pixels; null before one was open. */
  lastSelected: RefObject<number | null>;
  props: RowProps;
  /** For screen readers, because only a part of the list is in the page; -1 when the length is not known. */
  position: number;
  count: number;
}

function Row({ conversation, isShown, today, lastSelected, props, position, count }: RowInfo) {
  const t = useTranslations('chat');
  const tPresence = useTranslations('presence');
  const locale = useLocale();
  const name = useConversationName()(conversation);
  const preview = usePreview(conversation);
  const { id, last_activity_at: at, me, peer } = conversation;
  const isOnline = usePresence(isShown ? (peer?.id ?? null) : null)?.status === 'online';
  const isMuted = useIsMuted(conversation);
  const tMuting = useTranslations('muting');
  const unread = me.unread_count;

  return (
    <li {...props} className={styles.item} aria-posinset={position} aria-setsize={count}>
      <NavLink to={`/c/${id}`} className={styles.row ?? ''}>
        {({ isActive }) => (
          <>
            <ConversationPicture of={conversation} name={name} isOnline={isOnline} />
            <span className={styles.name} data-unread={unread > 0 || undefined} dir="auto">
              {name}
            </span>{' '}
            {isOnline && <span className={styles.spoken}>{tPresence('online')}</span>}
            <span className={styles.time}>
              {isMuted && (
                <>
                  <Icon name="bellOff" isSmall />
                  <span className={styles.spoken}>{tMuting('sign')}</span>{' '}
                </>
              )}
              <time dateTime={at}>{timeLabel(at, today, locale, t('yesterday'))}</time>
            </span>{' '}
            <span className={styles.preview} data-unread={unread > 0 || undefined} dir="auto">
              {preview.icon !== null && <Icon name={preview.icon} isSmall />}
              {preview.text}
            </span>
            {unread > 0 && (
              <>
                {' '}
                <span className={styles.count} data-quiet={isMuted || undefined} aria-hidden="true">
                  {countLabel(unread)}
                </span>
                <span className={styles.spoken}>
                  {isMany(unread) ? t('unreadMany') : t('unread', { count: unread })}
                </span>
              </>
            )}
            {isActive && <Selection last={lastSelected} />}
          </>
        )}
      </NavLink>
    </li>
  );
}

/** The background of the open conversation. It glides here from the row that was open before. */
function Selection({ last }: { last: RefObject<number | null> }) {
  const place = useRef<HTMLSpanElement>(null);
  useLayoutEffect(() => {
    const element = place.current;
    const list = element?.closest('ul');
    if (!element || !list) return;
    const top = () => element.getBoundingClientRect().top - list.getBoundingClientRect().top;
    const way = (last.current ?? top()) - top();
    if (way !== 0) {
      element.style.setProperty('--from', `${String(way)}px`);
      element.dataset.glides = '';
    }
    return () => {
      last.current = top();
    };
  }, [last]);
  return <span ref={place} className={styles.selection} />;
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
