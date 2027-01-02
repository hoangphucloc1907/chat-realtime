import { useEffect, useEffectEvent, useState } from 'react';
import { Link, matchPath, Outlet, useLocation } from 'react-router';
import { useTranslations } from 'use-intl';
import type { Schema } from '../../api/generated/contract';
import { EngineContext, useEngine, useLiveEngine } from '../../data/engine';
import { useConversation } from '../../data/inbox';
import { usePush } from '../../data/push';
import { useSession } from '../../data/session';
import { ErrorBoundary } from '../../shared/ui/ErrorBoundary';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import { useFitsPanel, useIsWide } from '../../shared/ui/useIsWide';
import { Covered } from '../../shared/useIsVisible';
import { followVisibleHeight } from '../../shared/visibleHeight';
import { Account } from './Account';
import styles from './ChatPage.module.css';
import { ConversationDetails } from './ConversationDetails';
import { ConversationList } from './ConversationList';
import { NotificationSettings } from './NotificationSettings';
import { Panel } from './Panel';
import { usePanel, type PanelName } from './panels';
import { PushQuestion } from './PushQuestion';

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

  const panel = usePanel();
  const tPush = useTranslations('push');
  // Nothing about notifications where the server sends none.
  const hasPush = usePush().status !== 'none';
  const open = isOpenable(panel.open, pathname, hasPush) ? panel.open : null;
  const isCovered = !useFitsPanel() && open !== null;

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
        <div
          className={styles.page}
          data-shows={isList && open === null ? 'list' : 'pane'}
          data-panel={open !== null || undefined}
        >
          <div className={styles.side}>
            <header className={styles.header}>
              {/* The heading of the screen only where nothing else is on it. */}
              {isList && !isWide && open === null ? (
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
                <ConversationList scroller={list} isShown={isWide || (isList && open === null)} />
              </ErrorBoundary>
              <div ref={setEnd} />
            </nav>
            <PushQuestion />
            <Account me={me} />
          </div>
          <main className={styles.pane}>
            {/* Another address gets another chance after a failure. */}
            <Covered value={isCovered}>
              <ErrorBoundary key={pathname}>{(isWide || !isList) && <Outlet />}</ErrorBoundary>
            </Covered>
          </main>
          {open !== null && (
            // In the place of the conversation it is the main part of the page; that one is hidden meanwhile. Always the
            // same element, so that it stays as it is when the window crosses this width.
            <div className={styles.panel} role={isCovered ? 'main' : undefined}>
              <ErrorBoundary key={open}>
                {open === 'notifications' ? (
                  <Panel title={tPush('title')} onClose={panel.close}>
                    <NotificationSettings />
                  </Panel>
                ) : (
                  <Details isMuteOpen={open === 'mute'} onClose={panel.close} />
                )}
              </ErrorBoundary>
            </div>
          )}
        </div>
      </div>
    </EngineContext>
  );
}

/** The settings only where the server sends notifications, and the details only of an open conversation. */
function isOpenable(name: PanelName | null, pathname: string, hasPush: boolean) {
  return name === 'notifications' ? hasPush : matchPath('/c/:id', pathname) !== null;
}

function Details({ isMuteOpen, onClose }: { isMuteOpen: boolean; onClose: () => void }) {
  const t = useTranslations('muting');
  const tChat = useTranslations('chat');
  const { pathname } = useLocation();
  const id = matchPath('/c/:id', pathname)?.params.id ?? '';
  const { conversation, isSearching, hasFailed } = useConversation(id);
  // The pane below says what is the matter with one that is not here, or that this user has left meanwhile.
  const isNothing =
    conversation === undefined ? !isSearching || hasFailed : conversation.me.left_at_seq != null;
  const close = useEffectEvent(onClose);
  useEffect(() => {
    if (isNothing) close();
  }, [isNothing]);

  if (isNothing) return null;
  return (
    <Panel title={t(conversation?.kind === 'group' ? 'detailsGroup' : 'details')} onClose={onClose}>
      {conversation === undefined ? (
        <p role="status">{tChat('loading')}</p>
      ) : (
        // What is open and what has failed belongs to one conversation, and to one way in.
        <ConversationDetails
          key={`${conversation.id} ${String(isMuteOpen)}`}
          conversation={conversation}
          isMuteOpen={isMuteOpen}
        />
      )}
    </Panel>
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
