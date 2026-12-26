import { createContext, use, useEffect, useState, useSyncExternalStore } from 'react';
import { session } from '../api/session';
import type { Conversation } from './inbox';
import { keepFresh } from './keepFresh';
import { createPeople, useGroupNames } from './people';
import { createThread, type Thread } from './thread';

/** The messages, drafts and names of one user. Another account starts with new ones. */
function createThreads(userId: string, onSent: () => void) {
  const all = new Map<string, Thread>();
  /** A request that starts later would carry the token of whoever is signed in then. */
  const isActive = () => {
    const now = session.current();
    return now.status === 'signedIn' && now.user.id === userId;
  };
  return {
    people: createPeople(isActive),
    of(conversationId: string) {
      const thread = all.get(conversationId) ?? createThread(conversationId, { isActive, onSent });
      all.set(conversationId, thread);
      return thread;
    },
  };
}

export const ThreadsContext = createContext<ReturnType<typeof createThreads> | null>(null);

/** `onSent`: the server has a new message of this user, so the list of conversations has changed. */
export function useLiveThreads(userId: string, onSent: () => void) {
  const [threads] = useState(() => createThreads(userId, onSent));
  return threads;
}

export function useThreads() {
  const threads = use(ThreadsContext);
  if (threads === null) throw new Error('useThreads() needs a ThreadsContext');
  return threads;
}

/** The messages of the conversation on screen, current while it is there. */
export function useThread(conversation: Conversation) {
  const threads = useThreads();
  const thread = threads.of(conversation.id);
  const state = useSyncExternalStore(thread.subscribe, thread.current);
  const joinedAt = conversation.me.joined_at_seq;

  useEffect(() => {
    thread.startAt(joinedAt);
    return keepFresh(thread.load);
  }, [thread, joinedAt]);

  // Whichever answer is newer: the one of the list or the one with the messages.
  const version = Math.max(conversation.head.membership_version, state.membershipVersion);
  useGroupNames(threads.people, conversation, version);

  const { head } = conversation;
  return {
    ...state,
    thread,
    /** With that version, so that somebody who has just come is not taken for somebody who has left. */
    conversation: { ...conversation, head: { ...head, membership_version: version } },
  };
}
