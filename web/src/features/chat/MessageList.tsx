import { useState } from 'react';
import { useLocale, useTranslations } from 'use-intl';
import type { Message } from '../../api/messages';
import type { Conversation } from '../../data/inbox';
import { useProblemText } from '../../data/problemText';
import type { Outgoing, Thread, useThread } from '../../data/threads';
import { Button } from '../../shared/ui/Button';
import { ErrorBoundary } from '../../shared/ui/ErrorBoundary';
import { VirtualRows, type RowProps } from '../../shared/ui/VirtualRows';
import { useToday } from '../../shared/useToday';
import { linkify } from './linkify';
import styles from './MessageList.module.css';
import { fallbackOf, useMessageText } from './messageText';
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
  written,
}: {
  conversation: Conversation;
  thread: Thread;
  messages: Message[];
} & Pick<ReturnType<typeof useThread>, 'outgoing' | 'hasOlder' | 'older' | 'written'>) {
  const t = useTranslations('messages');
  const tChat = useTranslations('chat');
  const myId = useMyId();
  const [scroller, setScroller] = useState<HTMLDivElement | null>(null);
  const [isAtEnd, setAtEnd] = useState(true);
  const lastSeq = messages.at(-1)?.seq ?? 0;
  // Where the reader left the end.
  const [seen, setSeen] = useState(lastSeq);
  if (isAtEnd && seen !== lastSeq) setSeen(lastSeq);
  const [jumps, setJumps] = useState(0);

  const rows = toRows(messages, outgoing, myId, hasOlder);
  const newCount = messages.filter(
    ({ seq, sender_id: sender }) => seq > seen && sender !== myId,
  ).length;
  const lastWritten = rows.findLast(
    ({ message }) =>
      message === undefined || (message.sender_id === myId && !message.type.startsWith('system.')),
  )?.key;
  return (
    <div className={styles.frame}>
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
                <button type="button" className={styles.link} onClick={thread.loadOlder}>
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
            goToEnd={`${String(written)} ${String(jumps)}`}
            onMove={({ firstRow, isAtEnd: isThere }) => {
              setAtEnd(isThere);
              if (firstRow < AHEAD && hasOlder && older === 'idle') thread.loadOlder();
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
                  isLastWritten={row.key === lastWritten}
                />
              </ErrorBoundary>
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
  const { kind, text, hasLinks } =
    message === undefined
      ? { kind: 'text' as const, text: outgoing.text, hasLinks: true }
      : textOf(message);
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
            {hasLinks ? <TextWithLinks text={text} /> : text}
          </p>
        </div>
        {outgoing?.state === 'failed' || outgoing?.state === 'waiting' ? (
          <NotSent outgoing={outgoing} thread={thread} />
        ) : outgoing?.state === 'sending' ? (
          <p className={styles.state}>{t('sending')}</p>
        ) : (
          isLastWritten && <p className={styles.state}>{t('sent')}</p>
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
    </p>
  );
}
