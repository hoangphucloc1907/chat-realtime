import { useEffect, useRef, type ReactNode } from 'react';
import { useTranslations } from 'use-intl';
import { push, usePush, usePushQuestion, type Answer, type Question } from '../../data/push';
import { useSession } from '../../data/session';
import { PRODUCT_NAME } from '../../shared/brand';
import { isPhone } from '../../shared/platform';
import { Button, ButtonLink } from '../../shared/ui/Button';
import { Icon } from '../../shared/ui/Icon';
import { usePanel } from './panels';
import styles from './PushQuestion.module.css';

/** ASSUMPTION: long enough to read it, and to hide what messages say. */
const READING = 8_000;

/** Back to where people write, so that answering costs nobody their place. */
function goOnWriting() {
  const input = document.querySelector<HTMLElement>('main textarea');
  // On a phone the list is on screen, and the conversation is not.
  (input ?? document.querySelector<HTMLElement>('h1'))?.focus();
}

/**
 * Above the own name, from the first own message on: whether this browser may tell about answers (FR-080). Never a dialog.
 * What was answered is said in the same place and goes away by itself.
 */
export function PushQuestion() {
  const t = useTranslations('push');
  const { status, busy, problem } = usePush();
  const { about, said, hiding } = usePushQuestion();
  const { linkTo } = usePanel();

  if (said !== null) return <Said key={said} hiding={hiding} said={said} />;
  const isLost = status === 'lost';
  if (!isLost && (about === null || (status !== 'off' && status !== 'install'))) return null;

  const decline = (
    <Button
      type="button"
      variant="plain"
      onClick={() => {
        push.decline();
        goOnWriting();
      }}
    >
      {t('no')}
    </Button>
  );
  if (busy === 'asking') {
    return (
      <Sheet key="asking" title={t('askingTitle')} text={isPhone() ? null : t('askingHint')}>
        {decline}
      </Sheet>
    );
  }
  if (status === 'install') {
    const { name = '', isGroup = false } = about ?? {};
    return (
      <Sheet
        title={t(isGroup ? 'questionGroup' : 'question', { name })}
        text={t('installHint', { app: PRODUCT_NAME })}
      >
        <ButtonLink {...linkTo('notifications')}>{t('showHow')}</ButtonLink>
        {decline}
      </Sheet>
    );
  }
  const title = isLost
    ? t('lostTitle')
    : t(about?.isGroup ? 'questionGroup' : 'question', { name: about?.name ?? '' });
  return (
    <Sheet
      title={title}
      text={
        problem !== null ? (
          <span className={styles.failed} role="alert">
            {t('turnOnFailed')}
          </span>
        ) : isLost ? (
          t('lostHint')
        ) : (
          t('questionHint', { app: PRODUCT_NAME })
        )
      }
    >
      <Button
        type="button"
        busy={busy !== null}
        onClick={() => {
          push.turnOn('question');
        }}
      >
        {busy !== null ? t('turningOn') : isLost ? t('turnOnAgain') : t('turnOn')}
      </Button>
      {decline}
    </Sheet>
  );
}

function Sheet({ title, text, children }: { title: string; text: ReactNode; children: ReactNode }) {
  return (
    <section className={styles.sheet} aria-label={title}>
      <p className={styles.title} role="status">
        <Icon name="bell" />
        <span>{title}</span>
      </p>
      {text !== null && <p className={styles.text}>{text}</p>}
      <div className={styles.buttons}>{children}</div>
    </section>
  );
}

function Said({ said, hiding }: { said: Answer; hiding: Question['hiding'] }) {
  const t = useTranslations('push');
  const session = useSession();
  // Of the account, so it may have been chosen long ago, or just now in the settings beside this.
  const isQuoted = session.status === 'signedIn' && session.user.push_preview_enabled;
  const place = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (said === 'on' || said === 'refused') goOnWriting();
  }, [said]);

  useEffect(() => {
    let timer = setTimeout(function end() {
      // Not while somebody reads it or is about to click.
      if (place.current?.matches(':hover, :focus-within')) timer = setTimeout(end, 2_000);
      else push.hush();
    }, READING);
    return () => {
      clearTimeout(timer);
    };
  }, [said, hiding]);

  return (
    <div ref={place} className={styles.said}>
      <span role="status">
        {said === 'refused'
          ? t('saidRefused')
          : said === 'declined'
            ? t('saidDeclined')
            : !isQuoted
              ? t('saidHidden')
              : hiding === 'failed'
                ? t('hideFailed')
                : t('saidOn')}
      </span>
      {said === 'on' && isQuoted && (
        <button
          type="button"
          className={styles.link}
          aria-disabled={hiding === 'running' || undefined}
          onClick={() => {
            void push.hideContent().then((isHidden) => {
              if (isHidden) goOnWriting();
            });
          }}
        >
          {hiding === 'failed' ? t('retry') : t('hide')}
        </button>
      )}
    </div>
  );
}
