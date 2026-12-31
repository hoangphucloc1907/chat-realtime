/** Without it the gateway does not say who is online (realtime-protocol §4). */
export const PRESENCE = 'presence.v1';

/** What this user may see of somebody. Nobody is told why there is nothing. */
export type PresenceOf =
  | { status: 'online' }
  /**
   * `seenAt`: when they were last seen, null when nothing is known. `age`: how long ago that was, by the clock of the
   * server, at the moment `at` of performance.now().
   */
  | { status: 'offline'; seenAt: string | null; age: number; at: number };

/** What the gateway has said about somebody, on its way to all tabs. */
export interface PresenceNews {
  data: Record<string, unknown>;
  /** When the server has sent it. */
  ts?: string | undefined;
  /** How long it has been here since then. */
  ago?: number;
}

/** realtime-protocol §12. */
const MOST_PEOPLE = 100;
/** ASSUMPTION: rows that pass by while somebody scrolls are gone after this time. */
const PAUSE = 300;

interface PresenceOptions {
  /** There is a connection, in whichever tab, and its gateway knows presence. */
  canAsk: () => boolean;
  /** Whether somebody looks at the page. */
  isSeen: () => boolean;
  send: (people: string[]) => void;
}

/**
 * Who of the people on screen is online (ADR-0011, flow F08). Only in memory, and only while the connection is open: what
 * was true before may be wrong now. The clock of this computer does not matter, only how long something takes.
 */
export function createPresence({ canAsk, isSeen, send }: PresenceOptions) {
  /** How many places on screen show each person; those who came last are at the end. */
  const wanted = new Map<string, number>();
  let known = new Map<string, PresenceOf>();
  let asked: string[] = [];
  let timer: ReturnType<typeof setTimeout> | undefined;
  const listeners = new Set<() => void>();

  function keep(isKept: (id: string) => boolean) {
    const left = new Map([...known].filter(([id]) => isKept(id)));
    if (left.size === known.size) return;
    known = left;
    for (const listener of listeners) listener();
  }

  function ask() {
    clearTimeout(timer);
    timer = undefined;
    if (!canAsk()) return;
    const people = isSeen() ? [...wanted.keys()].slice(-MOST_PEOPLE) : [];
    if (people.length === asked.length && people.every((id) => asked.includes(id))) return;
    asked = people;
    keep((id) => people.includes(id));
    send(people);
  }

  function forget() {
    clearTimeout(timer);
    timer = undefined;
    asked = [];
    keep(() => false);
  }

  return {
    /** This person is on screen now. Returns how to say that they are not any more. */
    watch(id: string) {
      wanted.set(id, (wanted.get(id) ?? 0) + 1);
      timer ??= setTimeout(ask, PAUSE);
      return () => {
        const count = (wanted.get(id) ?? 1) - 1;
        if (count > 0) wanted.set(id, count);
        else wanted.delete(id);
        timer ??= setTimeout(ask, PAUSE);
      };
    },
    of: (id: string) => known.get(id),
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
    /** A connection is open. */
    begin() {
      forget();
      ask();
    },
    end: forget,
    /** Somebody looks at the page again, or nobody does any more. */
    look() {
      if (!isSeen()) keep(() => false);
      ask();
    },
    /** Whom this tab has asked for. */
    asked: () => asked,
    /** What a `presence` frame says. */
    tell({ data, ts, ago = 0 }: PresenceNews) {
      const { user_id: id, status, last_seen_at: seen } = data;
      if (typeof id !== 'string' || !asked.includes(id)) return;
      const next = new Map(known);
      if (status === 'online') next.set(id, { status });
      else if (status === 'offline') {
        const age = Date.parse(String(ts)) - Date.parse(String(seen));
        next.set(id, {
          status,
          seenAt: Number.isNaN(age) ? null : String(seen),
          age: Math.max(0, age || 0),
          at: performance.now() - ago,
        });
      } else next.delete(id); // `hidden`, or something that this version does not know (ADR-0016).
      known = next;
      for (const listener of listeners) listener();
    },
  };
}
