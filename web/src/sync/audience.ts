import type { PresenceNews } from './presence';

/** realtime-protocol §12. */
const MOST_PEOPLE = 100;

interface AudienceOptions {
  /** Asks the gateway for these people, instead of those before. */
  ask: (people: string[]) => void;
  /** Tells all tabs about somebody. */
  tell: (news: PresenceNews) => void;
}

/**
 * Whom the tabs of this browser want to see, all of them together, in the tab with the connection. The gateway names each
 * person once, so what it has said is kept for the tab that asks later.
 */
export function createAudience({ ask, tell }: AudienceOptions) {
  /** By tab; the one that has changed last is at the end. */
  let lists = new Map<string, { people: string[]; isSilent: boolean }>();
  let asked: string[] = [];
  const known = new Map<string, { news: PresenceNews; at: number }>();

  function askForAll() {
    const all = new Set<string>();
    for (const { people } of lists.values()) {
      for (const id of people) {
        all.delete(id); // To the end.
        all.add(id);
      }
    }
    const people = [...all].slice(-MOST_PEOPLE);
    if (people.length === asked.length && people.every((id) => asked.includes(id))) return;
    const left = asked.filter((id) => !people.includes(id));
    asked = people;
    for (const id of left) {
      known.delete(id);
      // There are more than 100: nobody hears of this one any more, so what a tab still shows would grow old.
      if (all.has(id)) tell({ data: { user_id: id, status: 'hidden' } });
    }
    ask(people);
  }

  return {
    /** A tab wants to see these people, instead of those before. */
    set(tab: string, people: string[]) {
      const list = lists.get(tab);
      const before = list?.people ?? [];
      if (list && people.length === before.length && people.every((id) => before.includes(id))) {
        list.isSilent = false; // Only says that it is still there, so it keeps its place.
        return;
      }
      lists.delete(tab);
      if (people.length > 0) lists.set(tab, { people, isSilent: false });
      askForAll();
      for (const id of people) {
        const last = known.get(id);
        if (last && !before.includes(id)) tell({ ...last.news, ago: performance.now() - last.at });
      }
    },
    /** The gateway has said something about somebody. */
    hear(news: PresenceNews) {
      const id = news.data.user_id;
      if (typeof id !== 'string' || !asked.includes(id)) return;
      known.set(id, { news, at: performance.now() });
      tell(news);
    },
    /** There is another connection, or none any more. All tabs have to say again whom they want to see. */
    forget() {
      lists = new Map();
      asked = [];
      known.clear();
    },
    /** Forgets the tabs that have not said anything since the last time: one that has crashed cannot say that it goes. */
    sweep() {
      lists = new Map([...lists].filter(([, { isSilent }]) => !isSilent));
      for (const list of lists.values()) list.isSilent = true;
      askForAll();
    },
  };
}
