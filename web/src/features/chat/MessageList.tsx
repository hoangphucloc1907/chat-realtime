import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { useLocale, useTranslations } from 'use-intl';
import type { Message } from '../../api/messages';
import type { Conversation } from '../../data/inbox';
import { useProblemText } from '../../data/problemText';
import { readersOf, stateOf, type Readers, type ReceiptState } from '../../data/receipts';
import type { Outgoing, Thread, useThread } from '../../data/threads';
import { Button } from '../../shared/ui/Button';
import { ErrorBoundary } from '../../shared/ui/ErrorBoundary';
import { VirtualRows, type RowProps } from '../../shared/ui/VirtualRows';
import { isMany } from '../../shared/countLabel';
import { useIsVisible } from '../../shared/useIsVisible';
import { useToday } from '../../shared/useToday';
import { linkify } from './linkify';
import { MessageDetails } from './MessageDetails';
import styles from './MessageList.module.css';
import { fallbackOf, useMessageText } from './messageText';
import { useConversationName, useMyId, useSenderName } from './names';
import { Picture } from './Picture';
import { GroupReceipt } from './GroupReceipt';
import { lastSeqAt, toRows, type MessageRow } from './rows';
import { clock, dayLabel } from './timeLabel';

/** Older messages are asked for this many rows before the first one is reached. */
const AHEAD = 10;
/** Room for the state of older messages above the first row; the styles use the same number. */
const TOP = 56;

/** The messages of one conversation, without gaps and in the order of seq. */
export function MessageList({
  conversation,
  thread,
  messages,
  outgoing,
  hasOlder,
  older,
  isApart,
  newer,
  below,
  list,
  isEndChosen,
  ends,
  unread,
  visit,
  hasFailed,
  receipts,
}: {
  conversation: Conversation;
  thread: Thread;
  messages: Message[];
  /** The last sync of this conversation; events may arrive all the same. */
  hasFailed: boolean;
} & Pick<
  ReturnType<typeof useThread>,
  | 'outgoing'
  | 'hasOlder'
  | 'older'
  | 'isApart'
  | 'newer'
  | 'below'
  | 'list'
  | 'isEndChosen'
  | 'ends'
  | 'unread'
  | 'visit'
  | 'receipts'
>) {
  const t = useTranslations('messages');
  const tChat = useTranslations('chat');
  const myId = useMyId();
  const [scroller, setScroller] = useState<HTMLDivElement | null>(null);
  const [isAtEnd, setAtEnd] = useState(true);
  const [isScrolled, setScrolled] = useState(false);

  // What is on its way would look like the next message there.
  const rows = toRows(messages, isApart ? [] : outgoing, myId, hasOlder, unread?.after);
  // The last message that was on screen. Only what somebody could see counts as read (FR-071).
  const [lowest, setLowest] = useState(0);
  const isVisible = useIsVisible();
  const isReading = isVisible && visit !== null;
  useEffect(() => {
    if (isReading && lowest > 0) thread.markRead(lowest);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- `thread` is new with every change, always for this conversation.
  }, [isReading, visit?.number, lowest]);
  // A single message that comes to the end rises: an own one, or one that somebody sees arrive. Several at once are
  // history that is loaded. Set in the page and not by React, which may draw the row again when the server has answered.
  const [length, last] = [rows.length, rows.at(-1)];
  const before = useRef({ length, key: last?.key });
  useLayoutEffect(() => {
    const { length: lengthBefore, key } = before.current;
    before.current = { length, key: last?.key };
    if (length !== lengthBefore + 1 || key === undefined || key === last?.key) return;
    if (!isVisible || isApart || !(isAtEnd || last?.outgoing)) return;
    // Nothing would end then, and the row would rise as soon as somebody allows effects again.
    if (matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    const row = scroller?.querySelector<HTMLElement>(`[data-index="${String(length - 1)}"]`);
    if (!row) return;
    row.dataset.rises = '';
    const stop = () => delete row.dataset.rises;
    row.addEventListener('animationend', stop, { once: true });
    row.addEventListener('animationcancel', stop, { once: true });
    // eslint-disable-next-line react-hooks/exhaustive-deps -- Only for another last row; the rest is how it was found then.
  }, [length, last?.key]);
  const start = visit?.start ?? null;
  const startRow = rows.findIndex(({ message }) => start !== null && message?.seq === start + 1);
  // Those that nobody has seen yet. At the end there are none, also while the list still goes there.
  const newCount =
    isAtEnd || lowest === 0
      ? 0
      : messages.filter(({ seq, sender_id: sender }) => seq > lowest && sender !== myId).length +
        below;
  const lastWritten = rows.findLast(
    ({ message }) =>
      message === undefined || (message.sender_id === myId && !message.type.startsWith('system.')),
  );
  const lastMine = lastWritten?.message;
  const later = messages.filter(({ seq }) => seq > (lastMine?.seq ?? 0));
  // A former member learns nothing more, and what was true when they left may not be any longer (BR-008).
  const isMember = conversation.me.left_at_seq == null;
  // In a group somebody may have come with one of the messages that are missing, and the state would be wrong.
  const isStateKnown = isMember && !(isApart && conversation.kind === 'group');
  const receipt: Receipt | null =
    lastMine === undefined || !isStateKnown
      ? null
      : {
          state: stateOf(lastMine.seq, later, receipts, conversation, myId),
          readers: readersOf(lastMine.seq, later, receipts, conversation, myId),
        };
  const hasDetails = isMember && conversation.kind === 'group';
  const [detailsOf, setDetailsOf] = useState<string | null>(null);
  const detailed = hasDetails ? messages.find(({ id }) => id === detailsOf) : undefined;
  // Or they would open by themselves when the message is loaded again.
  if (detailsOf !== null && detailed === undefined) setDetailsOf(null);
  return (
    <div className={styles.frame} data-scrolled={isScrolled || undefined}>
      <div
        ref={setScroller}
        className={styles.scroller}
        role="log"
        aria-label={t('title')}
        // What arrives is announced by <Arrivals>; rows also appear here when somebody scrolls.
        aria-live="off"
        // eslint-disable-next-line jsx-a11y-x/no-noninteractive-tabindex -- Scrolling with the keyboard needs the focus.
        tabIndex={0}
        onScroll={({ currentTarget }) => {
          setScrolled(currentTarget.scrollTop > 0);
        }}
      >
        <div className={styles.content}>
          <div className={styles.older} role="status">
            {older === 'loading' && t('olderLoading')}
            {older === 'failed' && (
              <>
                {t('olderFailed')}{' '}
                <button type="button" className={styles.link} onClick={thread.loadOlder}>
                  {t('retry')}
                </button>
              </>
            )}
          </div>
          <VirtualRows
            key={list}
            goesOn={isApart}
            onStay={thread.stay}
            rows={rows}
            keyOf={({ key }) => key}
            scroller={scroller}
            estimate={64}
            paddingStart={TOP}
            fromEnd
            goToEnd={ends}
            begin={
              visit === null || !isVisible
                ? null
                : {
                    id: [visit.number, visit.isSettled, visit.start].join(' '),
                    row: isEndChosen || startRow === -1 ? null : startRow,
                    isFinal: visit.isSettled || isEndChosen,
                    followsFew: hasFailed,
                  }
            }
            onMove={({ firstRow, lastRow, isAtEnd: isThere }) => {
              setAtEnd(isThere);
              const seq = lastSeqAt(rows, lastRow);
              if (isReading && seq > lowest) setLowest(seq);
              if (firstRow < AHEAD && hasOlder && older === 'idle') thread.loadOlder();
              const isNearEnd = lastRow >= rows.length - AHEAD;
              if (isNearEnd && isApart && newer === 'idle') thread.loadNewer();
            }}
          >
            {(row, props) => (
              // One message that cannot be drawn must not take the others away (CG-49).
              <ErrorBoundary
                // Another version of the message gets another chance.
                key={`${row.key} ${String(row.message?.mod_seq ?? 0)}`}
                fallback={
                  <div {...props}>
                    <p className={styles.event} dir="auto">
                      {row.message === undefined
                        ? row.outgoing.text
                        : (fallbackOf(row.message) ?? tChat('unsupported'))}
                    </p>
                  </div>
                }
              >
                <Row
                  row={row}
                  props={props}
                  conversation={conversation}
                  thread={thread}
                  receipt={row.key === lastWritten?.key ? receipt : null}
                  onDetails={hasDetails ? setDetailsOf : null}
                  newCount={row.isFirstNew && unread ? unread.until - unread.after : null}
                />
              </ErrorBoundary>
            )}
          </VirtualRows>
          {isApart && (
            <div className={styles.next} role="status">
              {newer === 'loading' && t('nextLoading')}
              {newer === 'failed' && (
                <>
                  {t('nextFailed')}{' '}
                  <button type="button" className={styles.link} onClick={thread.loadNewer}>
                    {t('retry')}
                  </button>
                </>
              )}
            </div>
          )}
        </div>
      </div>
      {detailed !== undefined && (
        <MessageDetails
          key={detailed.id}
          message={detailed}
          conversation={conversation}
          receipts={receipts}
          onClose={() => {
            setDetailsOf(null);
            // The browser goes back to the button, unless its row has changed meanwhile.
            if (document.activeElement === document.body) scroller?.focus();
          }}
        />
      )}
      {newCount > 0 && (
        <div className={styles.newer}>
          <Button
            type="button"
            variant="secondary"
            onClick={() => {
              thread.goToNewest();
              scroller?.focus();
            }}
          >
            {isMany(newCount) ? t('newerMany') : t('newer', { count: newCount })}
          </Button>
        </div>
      )}
    </div>
  );
}

interface Receipt {
  state: ReceiptState;
  readers: Readers;
}

interface RowInfo {
  row: MessageRow;
  props: RowProps;
  conversation: Conversation;
  thread: Thread;
  /** Under the last own message; null under all others. */
  receipt: Receipt | null;
  /** Opens the details of a message; null where there are none. */
  onDetails: ((id: string) => void) | null;
  /** So many messages were new from this one on. */
  newCount: number | null;
}

function Row({ row, props, conversation, thread, receipt, onDetails, newCount }: RowInfo) {
  const t = useTranslations('messages');
  const locale = useLocale();
  const today = useToday();
  const myId = useMyId();
  const senderName = useSenderName(conversation);
  const conversationName = useConversationName();
  const textOf = useMessageText(conversation);

  const { message, outgoing, day, at, isFirst } = row;
  const { kind, text, hasLinks } =
    message === undefined
      ? { kind: 'text' as const, text: outgoing.text, hasLinks: true }
      : textOf(message);
  const dayLine = day !== null && (
    <p className={styles.day}>{dayLabel(day, today, locale, t('today'), t('yesterday'))}</p>
  );
  const newLine = newCount !== null && (
    <p className={styles.unread}>
      <span>{isMany(newCount) ? t('newerMany') : t('newer', { count: newCount })}</span>
    </p>
  );

  if (kind === 'event') {
    return (
      <div {...props}>
        {dayLine}
        {newLine}
        <p className={styles.event} dir="auto">
          {text}
        </p>
      </div>
    );
  }

  const isMine = message === undefined || message.sender_id === myId;
  const hasPicture = conversation.kind === 'group' && !isMine;
  const name = message === undefined ? '' : senderName(message.sender_id);
  return (
    <div {...props}>
      {dayLine}
      {newLine}
      <div
        className={styles.row}
        data-mine={isMine || undefined}
        data-first={isFirst || undefined}
        data-pictured={hasPicture || undefined}
      >
        {isFirst && hasPicture && (
          <span className={styles.picture}>
            <Picture name={name} id={message.sender_id} size="small" />
          </span>
        )}
        {isFirst && (
          <p className={styles.heading}>
            {hasPicture && (
              <>
                <bdi className={styles.name}>{name}</bdi>{' '}
              </>
            )}
            <time dateTime={at}>{clock(at, locale)}</time>
          </p>
        )}
        <div className={styles.line}>
          <p
            className={styles.bubble}
            data-state={kind === 'recalled' ? 'recalled' : outgoing?.state}
            dir="auto"
          >
            {hasLinks ? <TextWithLinks text={text} /> : text}
          </p>
          {/* Under the last own message its state leads there. */}
          {onDetails !== null && message !== undefined && receipt === null && (
            <button
              type="button"
              className={styles.details}
              aria-label={t('details')}
              aria-haspopup="dialog"
              title={t('details')}
              onClick={() => {
                onDetails(message.id);
              }}
            >
              <svg viewBox="0 0 20 20" aria-hidden="true">
                <circle cx="10" cy="10" r="7.6" />
                <path d="M10 9.2v4.4M10 6.4v.2" />
              </svg>
            </button>
          )}
        </div>
        {outgoing?.state === 'failed' || outgoing?.state === 'waiting' ? (
          <NotSent outgoing={outgoing} thread={thread} />
        ) : outgoing?.state === 'sending' ? (
          <p className={styles.state}>{t('sending')}</p>
        ) : (
          receipt !== null &&
          message !== undefined &&
          (onDetails !== null ? (
            <GroupReceipt
              {...receipt}
              nameOf={senderName}
              onDetails={() => {
                onDetails(message.id);
              }}
            />
          ) : (
            <p className={styles.state}>
              {receipt.state === 'read'
                ? t('readBy', { name: conversationName(conversation) })
                : t(receipt.state)}
            </p>
          ))
        )}
      </div>
    </div>
  );
}

/**
 * Text nodes and links, never HTML (SEC-010). A link opens a page that can neither reach this one nor see where the reader
 * came from. Its direction is its own, so that characters before it cannot make another address of it.
 */
function TextWithLinks({ text }: { text: string }) {
  return linkify(text).map(({ text: part, href }, index) =>
    href === undefined ? (
      part
    ) : (
      <a
        key={index}
        href={href}
        // The address as the browser understands it, with foreign letters in Punycode.
        title={href}
        target="_blank"
        rel="noopener noreferrer"
        referrerPolicy="no-referrer"
        dir="ltr"
      >
        {part}
      </a>
    ),
  );
}

/** Refused by the server, or waiting for the next attempt, which comes by itself (FR-050). */
function NotSent({ outgoing, thread }: { outgoing: Outgoing; thread: Thread }) {
  const t = useTranslations('messages');
  const textOf = useProblemText();
  const { state, problem, clientMsgId, canDiscard } = outgoing;
  if (state === 'waiting' && (problem?.code === 'network' || problem?.code === 'unauthorized')) {
    return <p className={styles.state}>{t('waiting')}</p>;
  }
  return (
    <p className={state === 'failed' ? styles.failed : styles.state}>
      <span>
        {state === 'waiting' ? (
          t(problem?.code === 'rate_limited' ? 'waitingTooFast' : 'waitingForServer')
        ) : (
          <>
            {t('failed')}{' '}
            {problem?.code === 'not_found' ? t('noAccess') : problem && textOf(problem)}
          </>
        )}
      </span>{' '}
      <span className={styles.actions}>
        <button
          type="button"
          className={styles.link}
          onClick={() => {
            thread.retry(clientMsgId);
          }}
        >
          {t('again')}
        </button>{' '}
        {/* Not while the others may have it already. */}
        {canDiscard && (
          <button
            type="button"
            className={styles.link}
            onClick={() => {
              thread.discard(clientMsgId);
            }}
          >
            {t('discard')}
          </button>
        )}
      </span>
    </p>
  );
}
