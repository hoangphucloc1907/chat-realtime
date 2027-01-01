import { useEffect, useSyncExternalStore } from 'react';
import { readMembers } from '../api/conversations';
import type { Schema } from '../api/generated/contract';
import type { Conversation } from './inbox';

type Person = Schema<'UserPublic'>;

interface PeopleState {
  /** Everybody whose name was seen in a list of members, also when they have left since (OQ-035). */
  known: ReadonlyMap<string, Person>;
  /** The `membership_version` for which the members of a group were read. */
  versions: ReadonlyMap<string, number>;
}

/** The names of the people in the groups of one user, in memory. Messages carry only the ID of their sender. */
export function createPeople(isActive: () => boolean) {
  let state: PeopleState = { known: new Map(), versions: new Map() };
  const running = new Set<string>();
  const wanted = new Map<string, number>();
  const listeners = new Set<() => void>();
  /** Who was found in which group. */
  const groups = new Map<string, Set<string>>();

  /** Reads the members of a group unless the list for this version is here. After a failure the next call tries again. */
  async function readGroup(id: string, version: number, isAgain = false) {
    if (!isAgain && (state.versions.get(id) ?? -1) >= version) return;
    wanted.set(id, Math.max(wanted.get(id) ?? 0, version));
    if (running.has(id)) return;
    running.add(id);
    const found: Person[] = [];
    let cursor: string | null = null;
    do {
      const { data, problem }: Awaited<ReturnType<typeof readMembers>> = await readMembers(
        id,
        cursor,
      );
      if (problem !== null || !isActive()) {
        running.delete(id);
        return;
      }
      found.push(...data.items.map(({ user }) => user));
      cursor = data.next_cursor ?? null;
    } while (cursor !== null);
    running.delete(id);
    groups.set(id, new Set(found.map((person) => person.id)));
    state = {
      known: new Map([...state.known, ...found.map((person) => [person.id, person] as const)]),
      versions: new Map(state.versions).set(id, version),
    };
    for (const listener of listeners) listener();
    // Somebody has come while the list was read.
    const newest = wanted.get(id) ?? version;
    if (newest > version) await readGroup(id, newest);
  }

  /** Something about this person has changed that does not count as a change of the members. */
  function readAgain(personId: string) {
    const [id] = [...groups].find(([, members]) => members.has(personId)) ?? [];
    if (id === undefined) return;
    void readGroup(id, state.versions.get(id) ?? 0, true);
  }

  return {
    readGroup,
    readAgain,
    current: () => state,
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
  };
}

export type People = ReturnType<typeof createPeople>;

export function usePeople(people: People) {
  return useSyncExternalStore(people.subscribe, people.current);
}

/** Keeps the names of an open group current. `version` is the newest one that is known. */
export function useGroupNames(people: People, conversation: Conversation, version: number) {
  const { id, kind, me } = conversation;
  // A former member gets no list (BR-008).
  const canRead = kind === 'group' && me.left_at_seq == null;
  useEffect(() => {
    if (canRead) void people.readGroup(id, version);
    // `conversation` is new with every load of the inbox: that is when a list that failed is asked for again.
  }, [people, canRead, id, version, conversation]);
}
