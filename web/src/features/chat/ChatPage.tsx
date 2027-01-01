import { useEffect, useState } from 'react';
import { Link, Outlet, useLocation } from 'react-router';
import { useTranslations } from 'use-intl';
import type { Schema } from '../../api/generated/contract';
import { EngineContext, useEngine, useLiveEngine } from '../../data/engine';
import { useSession } from '../../data/session';
import { ErrorBoundary } from '../../shared/ui/ErrorBoundary';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import { useIsWide } from '../../shared/ui/useIsWide';
import { followVisibleHeight } from '../../shared/visibleHeight';
import { Account } from './Account';
import styles from './ChatPage.module.css';
import { ConversationList } from './ConversationList';

/** Everything a signed-in user sees: the list, and beside it (on a phone instead of it) what the address says. */
export function ChatPage() {
  const current = useSession();
  // Another account, signed in from another tab, starts with nothing of this one.
  return current.status === 'signedIn' && <Chat key={current.user.id} me={current.user} />;
}

function Chat({ me }: { me: Schema<'Me'> }) {
  const t = useTranslations('chat');
  const engine = useLiveEngine(me.id);
  const { pathname } = useLocation();
  const isList = pathname === '/';
  const isWide = useIsWide();
  const [list, setList] = useState<HTMLElement | null>(null);
  const [end, setEnd] = useState<HTMLElement | null>(null);
  const [goesOn, setGoesOn] = useState(false);

  useEffect(followVisibleHeight, []);

  useEffect(() => {
    if (list === null || end === null) return;
    const onChange = (entries: IntersectionObserverEntry[]) => {
      setGoesOn(entries.at(-1)?.isIntersecting === false);
    };
    // One pixel of margin, because heights are not always whole numbers.
    const observer = new IntersectionObserver(onChange, { root: list, rootMargin: '1px' });
    observer.observe(end);
    return () => {
      observer.disconnect();
    };
  }, [list, end]);

  return (
    <EngineContext value={engine}>
      <div className={styles.app}>
        <Outdated />
        <div className={styles.page} data-shows={isList ? 'list' : 'pane'}>
          <div className={styles.side}>
            <header className={styles.header}>
              {/* The heading of the screen only where nothing else is on it. */}
              {isList && !isWide ? (
                <ScreenTitle>{t('title')}</ScreenTitle>
              ) : (
                <h2 className={styles.title}>{t('title')}</h2>
              )}
              <Link to="/new" className={styles.new} aria-label={t('new')} title={t('new')}>
                <svg className={styles.icon} viewBox="0 0 20 20" aria-hidden="true">
                  <path d="M10 3.5v13M3.5 10h13" />
                </svg>
              </Link>
            </header>
            <nav
              ref={setList}
              className={styles.list}
              data-goes-on={goesOn || undefined}
              aria-label={t('title')}
            >
              <ErrorBoundary>
                <ConversationList scroller={list} isShown={isWide || isList} />
              </ErrorBoundary>
              <div ref={setEnd} />
            </nav>
            <Account me={me} />
          </div>
          <main className={styles.pane}>
            {/* Another address gets another chance after a failure. */}
            <ErrorBoundary key={pathname}>{(isWide || !isList) && <Outlet />}</ErrorBoundary>
          </main>
        </div>
      </div>
    </EngineContext>
  );
}

/** The server refuses the WebSocket of this version (4009). Everything goes on, but new messages come late. */
function Outdated() {
  const t = useTranslations('chat');
  const { status } = useEngine();
  // There from the beginning, so that a screen reader reads what comes into it.
  return (
    <p className={styles.outdated} role="status">
      {status.isOutdated && (
        <>
          {t('outdated')}{' '}
          <button
            type="button"
            onClick={() => {
              location.reload();
            }}
          >
            {t('reload')}
          </button>
        </>
      )}
    </p>
  );
}
