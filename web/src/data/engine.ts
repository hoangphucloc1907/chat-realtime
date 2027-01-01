import { useLiveQuery } from 'dexie-react-hooks';
import { createContext, use, useCallback, useEffect, useState, useSyncExternalStore } from 'react';
import { session } from '../api/session';
import { createEngine, type Engine } from '../sync/engine';
import { canTakeTurns } from '../shared/tabs';
import { deleteStores, isStoreAsleep } from '../sync/store';
import { keepFresh } from './keepFresh';
import { openedConversations } from './openedConversations';
import { createFiles } from './files';
import { createPeople } from './people';

/** The conversations in the local store and how far down the list was read; undefined while nobody has looked. */
const readConversations = ({ store, userId }: Engine) =>
  store.transaction('r', store.conversations, store.inbox, async () => ({
    conversations: await store.conversations.toArray(),
    until: (await store.inbox.get('inbox'))?.until,
    opened: openedConversations(userId),
  }));

/**
 * What the store cannot answer (it is closed after signing out, or the browser blocks it) is not there. While the page is
 * frozen nobody asks it, and what was there last stays.
 */
export const orNothing = <Data>(query: () => Promise<Data>) => {
  let last: Data | undefined;
  return async () => {
    if (isStoreAsleep()) return last;
    try {
      last = await query();
      return last;
    } catch {
      return undefined;
    }
  };
};

/** The sync engine of this user, running while the component is on screen, and what all screens read of it. */
export function useLiveEngine(userId: string) {
  const [{ engine, people, files }] = useState(() => {
    const created = createEngine(userId);
    return {
      engine: created,
      people: createPeople(created.isActive),
      files: createFiles(created.store, created.isActive),
    };
  });
  useEffect(() => {
    const stop = engine.start();
    // Where tabs cannot take turns, not one that was opened in the background: it would take the connection from the one
    // that somebody reads, because a device has only one (4002).
    const connectOnceSeen = () => {
      if (!canTakeTurns() && document.visibilityState !== 'visible') return;
      document.removeEventListener('visibilitychange', connectOnceSeen);
      void engine.connect();
    };
    document.addEventListener('visibilitychange', connectOnceSeen);
    connectOnceSeen();
    // Every 15 s while there is no WebSocket, or while something could not be read (realtime-protocol §9).
    const stopAsking = keepFresh(engine.refresh, () => !engine.isCurrent());
    return () => {
      document.removeEventListener('visibilitychange', connectOnceSeen);
      stopAsking();
      stop();
      files.previews.clear();
    };
  }, [engine, files]);
  const stored = useLiveQuery(
    orNothing(() => readConversations(engine)),
    [engine],
  );
  /**
   * A profile picture is not there any more: the person has another one, or none. Nothing tells that to the others, so they
   * are asked for, once for each picture.
   */
  const [missed] = useState(() => new Set<string>());
  const renewPerson = useCallback(
    (personId: string, pictureId: string) => {
      if (missed.has(pictureId)) return;
      missed.add(pictureId);
      people.readAgain(personId);
      void engine.loadInbox();
    },
    [engine, people, missed],
  );
  return { engine, people, files, stored, renewPerson };
}

export const EngineContext = createContext<ReturnType<typeof useLiveEngine> | null>(null);

export function useEngine() {
  const live = use(EngineContext);
  if (live === null) throw new Error('useEngine() needs an EngineContext');
  const status = useSyncExternalStore(live.engine.subscribe, live.engine.current);
  return { ...live, status };
}

/** Names the visit between signing in and signing out, the same in all tabs. It is a random number. */
const VISIT = 'chat-core.visit';
const currentVisit = () => {
  try {
    return localStorage.getItem(VISIT);
  } catch {
    return null; // The browser blocks storage.
  }
};
const setVisit = (visit: string | null) => {
  try {
    if (visit === null) localStorage.removeItem(VISIT);
    else localStorage.setItem(VISIT, visit);
  } catch {
    // See above.
  }
};

/**
 * Without a session no message of anybody stays in this browser: after signing out, on whichever page and in whichever
 * tab (FR-004), and after the server has ended the session (F16). Returns how to stop.
 *
 * A tab that was asleep may learn of the end only when somebody has signed in again in another one. The data belong to
 * the new visit by then, and stay.
 */
export function deleteStoresWithoutSession() {
  let mine: string | null = null;
  return session.subscribe(() => {
    const { status } = session.current();
    if (status === 'signedIn' && mine === null) {
      mine = currentVisit() ?? crypto.randomUUID();
      setVisit(mine);
    }
    if (status !== 'signedOut') return;
    const now = currentVisit();
    if (now === null || mine === null || now === mine) {
      setVisit(null);
      void deleteStores().catch(() => undefined);
    }
    mine = null;
  });
}
