import { useState } from 'react';
import { useLocale, useTranslations } from 'use-intl';
import type { Conversation } from '../../data/inbox';
import { useProblemText } from '../../data/problemText';
import type { Outgoing, Thread, ThreadState } from '../../data/thread';
import { Button } from '../../shared/ui/Button';
import { VirtualRows, type RowProps } from '../../shared/ui/VirtualRows';
import { useToday } from '../../shared/useToday';
import styles from './MessageList.module.css';
import { useMessageText } from './messageText';
import { useMyId, useSenderName } from './names';
import { Picture } from './Picture';
import { toRows, type MessageRow } from './rows';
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
  openedAt,
}: {
  conversation: Conversation;
  thread: Thread;
  messages: NonNullable<ThreadState['messages']>;
  /** The last seq when the conversation was opened; null until its messages are here. */
  openedAt: number | null;
} & Pick<ThreadState, 'outgoing' | 'hasOlder' | 'older'>) {
  const t = useTranslations('messages');
  const myId = useMyId();
  const [scroller, setScroller] = useState<HTMLDivElement | null>(null);
  const [isAtEnd, setAtEnd] = useState(true);
  const lastSeq = messages.at(-1)?.seq ?? 0;
  // Where the reader left the end.
  const [seen, setSeen] = useState(lastSeq);
  if (isAtEnd && seen !== lastSeq) setSeen(lastSeq);
  const [jumps, setJumps] = useState(0);

  const rows = toRows(messages, outgoing, myId, hasOlder);
  const isFromOther = (seq: number) => (message: { seq: number; sender_id: string }) =>
    message.seq > seq && message.sender_id !== myId;
  const newCount = messages.filter(isFromOther(seen)).length;
  const lastWritten = rows.findLast(
    ({ message }) =>
      message === undefined || (message.sender_id === myId && !message.type.startsWith('system.')),
  )?.key;
  // Sending leads to the end; an answer of the server does not change this value.
  const written = outgoing.at(-1)?.clientMsgId;
  const [target, setTarget] = useState(written);
  if (written !== undefined && written !== target) setTarget(written);

  return (
    <div className={styles.frame}>
      <Arrivals
        conversation={conversation}
        messages={openedAt === null ? [] : messages.filter(isFromOther(openedAt))}
        hasFailed={outgoing.some(({ state }) => state === 'failed')}
      />
      <div
        ref={setScroller}
        className={styles.scroller}
        role="log"
        aria-label={t('title')}
        // What arrives is announced by <Arrivals>; rows also appear here when somebody scrolls.
        aria-live="off"
        // eslint-disable-next-line jsx-a11y-x/no-noninteractive-tabindex -- Scrolling with the keyboard needs the focus.
        tabIndex={0}
      >
        <div className={styles.content}>
          <div className={styles.older} role="status">
            {older === 'loading' && t('olderLoading')}
            {older === 'failed' && (
              <>
                {t('olderFailed')}{' '}
                <button
                  type="button"
                  className={styles.link}
                  onClick={() => void thread.loadOlder()}
                >
                  {t('retry')}
                </button>
              </>
            )}
          </div>
          <VirtualRows
            rows={rows}
            keyOf={({ key }) => key}
            scroller={scroller}
            estimate={64}
            paddingStart={TOP}
            fromEnd
            goToEnd={`${target ?? ''} ${String(jumps)}`}
            onMove={({ firstRow, isAtEnd: isThere }) => {
              setAtEnd(isThere);
              if (firstRow < AHEAD && hasOlder && older === 'idle') void thread.loadOlder();
            }}
          >
            {(row, props) => (
              <Row
                key={row.key}
                row={row}
                props={props}
                conversation={conversation}
                thread={thread}
                isLastWritten={row.key === lastWritten}
              />
            )}
          </VirtualRows>
        </div>
      </div>
      {newCount > 0 && (
        <div className={styles.newer}>
          <Button
            type="button"
            onClick={() => {
              setJumps(jumps + 1);
              scroller?.focus();
            }}
          >
            {t('newer', { count: newCount })}
          </Button>
        </div>
      )}
    </div>
  );
}

interface RowInfo {
  row: MessageRow;
  props: RowProps;
  conversation: Conversation;
  thread: Thread;
  isLastWritten: boolean;
}

function Row({ row, props, conversation, thread, isLastWritten }: RowInfo) {
  const t = useTranslations('messages');
  const locale = useLocale();
  const today = useToday();
  const myId = useMyId();
  const senderName = useSenderName(conversation);
  const textOf = useMessageText(conversation);

  const { message, outgoing, day, at, isFirst, isLast } = row;
  const { kind, text } =
    message === undefined ? { kind: 'text' as const, text: outgoing.text } : textOf(message);
  const dayLine = day !== null && (
    <p className={styles.day}>{dayLabel(day, today, locale, t('today'), t('yesterday'))}</p>
  );

  if (kind === 'event') {
    return (
      <div {...props}>
        {dayLine}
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
      <div className={styles.row} data-mine={isMine || undefined} data-first={isFirst || undefined}>
        {isFirst && (
          <p className={styles.heading} data-indented={hasPicture || undefined}>
            {hasPicture && (
              <>
                <bdi className={styles.name}>{name}</bdi>{' '}
              </>
            )}
            <time dateTime={at}>{clock(at, locale)}</time>
          </p>
        )}
        <div className={styles.line}>
          {hasPicture && (
            <span className={styles.picture}>
              {isLast && <Picture name={name} id={message.sender_id} isSmall />}
            </span>
          )}
          <p
            className={styles.bubble}
            data-state={kind === 'recalled' ? 'recalled' : outgoing?.state}
            data-last={isLast || undefined}
            dir="auto"
          >
            {text}
          </p>
        </div>
        {outgoing?.state === 'failed' ? (
          <Failed outgoing={outgoing} thread={thread} />
        ) : outgoing?.state === 'sending' ? (
          <p className={styles.state}>{t('sending')}</p>
        ) : (
          isLastWritten && <p className={styles.state}>{t('sent')}</p>
        )}
      </div>
    </div>
  );
}

function Failed({ outgoing, thread }: { outgoing: Outgoing; thread: Thread }) {
  const t = useTranslations('messages');
  const textOf = useProblemText();
  const { problem, clientMsgId } = outgoing;
  const reason =
    problem === null || problem.code === 'network' || problem.code === 'unauthorized'
      ? null
      : problem.code === 'not_found'
        ? t('noAccess')
        : textOf(problem);
  return (
    <p className={styles.failed}>
      <span>
        {t('failed')} {reason}
      </span>{' '}
      <button
        type="button"
        className={styles.link}
        onClick={() => {
          thread.retry(clientMsgId);
        }}
      >
        {t('again')}
      </button>{' '}
      <button
        type="button"
        className={styles.link}
        onClick={() => {
          thread.discard(clientMsgId);
        }}
      >
        {t('discard')}
      </button>
    </p>
  );
}

/**
 * Tells a screen reader what others write while the conversation is open, but not history that is loaded, and that a
 * message could not be sent.
 */
function Arrivals({
  conversation,
  messages,
  hasFailed,
}: {
  conversation: Conversation;
  messages: NonNullable<ThreadState['messages']>;
  hasFailed: boolean;
}) {
  const t = useTranslations('chat');
  const tMessages = useTranslations('messages');
  const senderName = useSenderName(conversation);
  const textOf = useMessageText(conversation);
  return (
    <div className={styles.arrivals} aria-live="polite">
      {messages.slice(-5).map((message) => {
        const { kind, text } = textOf(message);
        return (
          <p key={message.id}>
            {kind === 'text' ? t('preview', { who: senderName(message.sender_id), text }) : text}
          </p>
        );
      })}
      {hasFailed && <p>{tMessages('failed')}</p>}
    </div>
  );
}
