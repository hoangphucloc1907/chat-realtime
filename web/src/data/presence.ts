import { useEffect, useSyncExternalStore } from 'react';
import { useEngine } from './engine';
import { useIsOffline } from './inbox';

export type SeenPresence =
  | { status: 'online' }
  /** `seenAt` is null when nothing is known about it. */
  | { status: 'offline'; seenAt: string | null; minutesAgo: number };

/** ASSUMPTION: "3 minutes ago" may be late by this. */
const PAUSE = 10_000;
const MINUTE = 60_000;

/**
 * Whether somebody who is on screen is online, or when they were last seen; undefined when this user may not know it, or
 * nobody can say it at the moment. Null for a conversation without another person, or one that is not on screen.
 */
export function usePresence(personId: string | null): SeenPresence | undefined {
  const { presence } = useEngine().engine;
  const isOffline = useIsOffline();
  useEffect(() => (personId === null ? undefined : presence.watch(personId)), [presence, personId]);
  const known = useSyncExternalStore(presence.subscribe, () =>
    personId === null ? undefined : presence.of(personId),
  );
  const minutesAgo = useSyncExternalStore(everyMoment, () =>
    known?.status === 'offline'
      ? Math.floor((known.age + performance.now() - known.at) / MINUTE)
      : 0,
  );
  if (known === undefined || isOffline) return undefined;
  return known.status === 'online' ? known : { ...known, minutesAgo };
}

function everyMoment(listener: () => void) {
  const timer = setInterval(listener, PAUSE);
  document.addEventListener('visibilitychange', listener);
  return () => {
    clearInterval(timer);
    document.removeEventListener('visibilitychange', listener);
  };
}
