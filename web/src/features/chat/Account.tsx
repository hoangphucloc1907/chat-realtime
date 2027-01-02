import { useEffect, useId, useRef, useState } from 'react';
import { Link } from 'react-router';
import { useLocale, useTranslations } from 'use-intl';
import type { Schema } from '../../api/generated/contract';
import { session } from '../../api/session';
import { usePush } from '../../data/push';
import { useChooseLocale } from '../../shared/i18n/locale';
import { chooseTheme, useTheme } from '../../shared/theme';
import { Notice } from '../../shared/ui/Notice';
import styles from './Account.module.css';
import { usePanel } from './panels';
import { Picture } from './Picture';

/** Something to operate, so the focus belongs there. A heading takes it only to be read (ScreenTitle). */
const isControl = (element: Element | null) => element?.matches('body, [tabindex="-1"]') === false;

/** Below the list: who is signed in, and the settings menu. How signing out goes is visible with and without the menu. */
export function Account({ me }: { me: Schema<'Me'> }) {
  const t = useTranslations('chat');
  const [signingOut, setSigningOut] = useState<'no' | 'running' | 'failed'>('no');
  const [isOpen, setOpen] = useState(false);
  const place = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const menuId = useId();

  useEffect(() => {
    if (!isOpen) return;
    const onKeyDown = ({ key }: KeyboardEvent) => {
      if (key !== 'Escape') return;
      setOpen(false);
      button.current?.focus();
    };
    const isInside = (target: EventTarget | null) =>
      target instanceof Node && place.current?.contains(target) === true;
    // The keyboard goes on to something else.
    const onFocus = ({ target }: FocusEvent) => {
      if (target instanceof Element && isControl(target) && !isInside(target)) setOpen(false);
    };
    document.addEventListener('keydown', onKeyDown);
    document.addEventListener('focusin', onFocus);
    return () => {
      document.removeEventListener('keydown', onKeyDown);
      document.removeEventListener('focusin', onFocus);
    };
  }, [isOpen]);

  async function signOut() {
    if (signingOut === 'running') return;
    setSigningOut('running');
    const problem = await session.signOut();
    setSigningOut(problem === null ? 'no' : 'failed');
    if (problem === null) return;
    // The menu would cover what is said about it.
    if (place.current?.contains(document.activeElement)) button.current?.focus();
    setOpen(false);
  }

  return (
    <footer className={styles.account}>
      {signingOut === 'failed' && <Notice tone="danger">{t('signOutFailed')}</Notice>}
      <div ref={place} className={styles.me}>
        <Picture name={me.display_name} id={me.id} pictureId={me.avatar_attachment_id} />
        <div className={styles.who}>
          <bdi className={styles.name}>{me.display_name}</bdi>
          <span className={styles.state} role="status">
            {signingOut === 'running' && !isOpen && t('signingOut')}
          </span>
        </div>
        <button
          ref={button}
          type="button"
          className={styles.open}
          aria-expanded={isOpen}
          aria-controls={isOpen ? menuId : undefined}
          aria-label={t('settings')}
          // While the menu is open the button lies below all of it and takes every click beside it (the styles).
          title={isOpen ? undefined : t('settings')}
          onClick={() => {
            setOpen(!isOpen);
          }}
        >
          <svg className={styles.icon} viewBox="0 0 20 20" aria-hidden="true">
            <path d="M3 6h7M14 6h3M3 14h3M10 14h7" />
            <circle cx="12" cy="6" r="2" />
            <circle cx="8" cy="14" r="2" />
          </svg>
        </button>
        {isOpen && (
          <div id={menuId} className={styles.menu} role="group" aria-label={t('settings')}>
            <Pages
              onLeave={() => {
                // From there the next page takes it, but not when it is on screen already.
                button.current?.focus();
                setOpen(false);
              }}
            />
            <Display />
            <hr />
            <button
              type="button"
              className={styles.item}
              aria-disabled={signingOut === 'running' || undefined}
              onClick={() => {
                void signOut();
              }}
            >
              {signingOut === 'running' ? t('signingOut') : t('signOut')}
            </button>
          </div>
        )}
      </div>
    </footer>
  );
}

function Pages({ onLeave }: { onLeave: () => void }) {
  const t = useTranslations('chat');
  return (
    <>
      <Link to="/picture" className={styles.item} onClick={onLeave}>
        {t('picture')}
      </Link>
      <Notifications onLeave={onLeave} />
      <Link to="/status" className={styles.item} onClick={onLeave}>
        {t('status')}
      </Link>
      <Link to="/password" className={styles.item} onClick={onLeave}>
        {t('changePassword')}
      </Link>
    </>
  );
}

/** Whether they are on is said only once it is known, so that no word changes before the eyes of somebody. */
function Notifications({ onLeave }: { onLeave: () => void }) {
  const t = useTranslations('push');
  const { status } = usePush();
  const { linkTo } = usePanel();
  if (status === 'none') return null;
  const isKnown = status !== 'unknown' && status !== 'failed';
  return (
    <Link {...linkTo('notifications')} className={styles.item} onClick={onLeave}>
      {t('title')}{' '}
      <span className={styles.value}>{isKnown && (status === 'on' ? t('on') : t('off'))}</span>
    </Link>
  );
}

/** What is chosen now; a click takes the other one, and the menu stays, so that everybody sees what has changed. */
function Display() {
  const t = useTranslations('display');
  const chooseLocale = useChooseLocale();
  const isDark = useTheme() === 'dark';
  const isVietnamese = useLocale() === 'vi';
  return (
    <>
      <button
        type="button"
        className={styles.item}
        onClick={() => {
          chooseLocale(isVietnamese ? 'en' : 'vi');
        }}
      >
        {t('language')}{' '}
        <span className={styles.value}>{isVietnamese ? 'Tiếng Việt' : 'English'}</span>
      </button>
      <button
        type="button"
        className={styles.item}
        onClick={() => {
          chooseTheme(isDark ? 'light' : 'dark');
        }}
      >
        {t('theme')} <span className={styles.value}>{isDark ? t('dark') : t('light')}</span>
      </button>
    </>
  );
}
