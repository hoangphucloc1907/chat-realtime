import { useId, useRef, useState } from 'react';
import { useLocale, useTranslations } from 'use-intl';
import type { Conversation } from '../../data/inbox';
import { useMuting } from '../../data/muting';
import { useProblemText } from '../../data/problemText';
import { serverNow } from '../../shared/serverClock';
import { Icon } from '../../shared/ui/Icon';
import { useFitsPanel } from '../../shared/ui/useIsWide';
import styles from './ConversationDetails.module.css';
import { useConversationName } from './names';
import { ConversationPicture } from './Picture';
import { clock } from './timeLabel';

const HOUR = 60 * 60;
const TIMES = [
  ['hour', HOUR],
  ['hours8', 8 * HOUR],
  ['week', 7 * 24 * HOUR],
  ['always', 'infinity'],
] as const;

/**
 * About a conversation and what somebody can do with it, in the panel. Each thing is a part of its own below the name, so
 * that STORY-0210 adds members and the rest here.
 */
export function ConversationDetails({
  conversation,
  isMuteOpen,
}: {
  conversation: Conversation;
  /** Somebody came here to mute it, for example from a notification. */
  isMuteOpen: boolean;
}) {
  const t = useTranslations('chat');
  const name = useConversationName()(conversation);
  // Below the title of the page, or of the panel beside the conversation: no level is left out.
  const Name = useFitsPanel() ? 'h3' : 'h2';
  const { kind, peer, member_count: count } = conversation;
  const about =
    kind === 'group' ? count && t('memberCount', { count }) : peer?.username && `@${peer.username}`;
  return (
    <>
      <div className={styles.who}>
        <ConversationPicture of={conversation} name={name} size="medium" />
        <Name className={styles.name} dir="auto">
          {name}
        </Name>
        {about && <p className={styles.about}>{about}</p>}
      </div>
      <Muting conversation={conversation} isOpenAtFirst={isMuteOpen} />
    </>
  );
}

function Muting({
  conversation,
  isOpenAtFirst,
}: {
  conversation: Conversation;
  isOpenAtFirst: boolean;
}) {
  const t = useTranslations('muting');
  const textOf = useProblemText();
  const untilText = useUntilText();
  const { isMuted, until, pending, problem, change } = useMuting(conversation);
  const [isOpen, setOpen] = useState(isOpenAtFirst);
  const [said, setSaid] = useState('');
  const part = useRef<HTMLElement>(null);
  const row = useRef<HTMLButtonElement>(null);
  const timesId = useId();
  const isChoosing = isOpen && !isMuted;
  const isBusy = pending !== undefined;

  async function choose(time: Parameters<typeof change>[0]) {
    setSaid('');
    if (!(await change(time))) return;
    setOpen(false);
    setSaid(time === null ? t('isOn') : t('isMuted'));
    // The time that was chosen is not there any more. Somebody who writes meanwhile keeps the focus.
    if (document.activeElement === document.body || part.current?.contains(document.activeElement))
      row.current?.focus();
  }

  return (
    <section ref={part}>
      <button
        ref={row}
        type="button"
        className={styles.row}
        aria-expanded={isMuted ? undefined : isChoosing}
        aria-controls={isChoosing ? timesId : undefined}
        aria-disabled={isBusy || undefined}
        data-busy={pending === null || undefined}
        onClick={() => {
          if (isBusy) return;
          if (isMuted) void choose(null);
          else setOpen(!isOpen);
        }}
      >
        <Icon name={isMuted ? 'bellOff' : 'bell'} />
        <span className={styles.words}>
          {isMuted ? t('turnOn') : t('mute')}
          {(isMuted || isChoosing) && (
            <span className={styles.hint}>
              {isMuted ? t('until', { until: untilText(until) }) : t('hint')}
            </span>
          )}
        </span>
        {!isMuted && (
          <span className={styles.turn}>
            <Icon name="next" />
          </span>
        )}
      </button>
      {isChoosing && (
        <div id={timesId} className={styles.times} role="group" aria-label={t('howLong')}>
          {TIMES.map(([name, time]) => (
            <button
              key={name}
              type="button"
              className={styles.row}
              aria-disabled={isBusy || undefined}
              data-busy={pending === time || undefined}
              onClick={() => void choose(time)}
            >
              {t(name)}
            </button>
          ))}
        </div>
      )}
      <p className={styles.spoken} role="status">
        {said}
      </p>
      {problem !== null && (
        <p className={styles.failed} role="alert">
          {problem.code === 'network' ? t('failed') : textOf(problem)}
        </p>
      )}
    </section>
  );
}

/** "until 10:20", and for more than a day "until Friday, 8 January". */
function useUntilText() {
  const t = useTranslations('muting');
  const locale = useLocale();
  return (until: string | null) => {
    if (until === null || until === 'infinity') return t('untilTurnedOn');
    const isSoon = Date.parse(until) - serverNow() < 24 * HOUR * 1000;
    const day = new Intl.DateTimeFormat(locale, {
      weekday: 'long',
      day: 'numeric',
      month: locale === 'vi' ? 'numeric' : 'long',
    });
    return t('untilTime', {
      // In the middle of a sentence: "đến thứ Bảy", while the format begins with a capital letter.
      time: isSoon
        ? clock(until, locale)
        : day.format(new Date(until)).replace(/^Thứ|^Chủ/, (word) => word.toLowerCase()),
    });
  };
}
