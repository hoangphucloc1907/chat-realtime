import { useState } from 'react';
import { muteConversation, type MuteTime } from '../api/conversations';
import type { Problem } from '../api/problem';
import { useIsAhead } from '../shared/serverClock';
import { useEngine } from './engine';
import type { Conversation } from './inbox';

/** Whether a conversation is muted now. Ends by itself, also while the page is open (FR-028). */
export function useIsMuted({ me }: Conversation): boolean {
  const until = me.muted_until ?? null;
  const isForever = until === 'infinity';
  const isAhead = useIsAhead(isForever ? null : until);
  return isForever || isAhead;
}

/** Mutes a conversation or turns it on again. What is on screen is always what the server has stored. */
export function useMuting(conversation: Conversation) {
  const { engine } = useEngine();
  const isMuted = useIsMuted(conversation);
  /** What is being stored; undefined when nothing is. */
  const [pending, setPending] = useState<MuteTime>();
  const [failure, setFailure] = useState<{ problem: Problem; version: number } | null>(null);
  const version = conversation.me.settings_version ?? 0;

  async function change(time: MuteTime) {
    if (pending !== undefined) return false;
    setPending(time);
    setFailure(null);
    const result = await muteConversation(conversation.id, time);
    const failed = result.data === null ? result.problem : await engine.takeOver(result.data);
    setPending(undefined);
    setFailure(failed && { problem: failed, version });
    return failed === null;
  }

  return {
    isMuted,
    until: conversation.me.muted_until ?? null,
    pending,
    // The answer may have been lost after the change was stored: then it arrives like one from another device.
    problem: failure?.version === version ? failure.problem : null,
    change,
  };
}
