import { useCallback, useEffect, useRef, useState } from 'react';
import { quoteMessages, readMe } from '../api/push';
import { session } from '../api/session';
import { useSession } from './session';

/**
 * Whether notifications say what is in a message, on all devices of the account (FR-082). Shows what the server has
 * answered; until then, and when it does not answer, nobody knows, and the page says so.
 */
export function useQuoting() {
  const current = useSession();
  /** Asked while this page is open. The session has the value, so that other tabs and places see a change, too. */
  const [isRead, setRead] = useState(false);
  const [choice, setChoice] = useState<boolean | null>(null);
  const [hasFailed, setFailed] = useState(false);
  const asked = useRef(0);
  const isOlder = (question: number) => question !== asked.current;

  const read = useCallback(async () => {
    const mine = ++asked.current;
    const { data } = await readMe();
    if (mine !== asked.current) return;
    if (data !== null) session.update(data);
    setRead((before) => before || data !== null);
    setFailed(data === null);
  }, []);

  useEffect(() => {
    const questions = asked;
    void read();
    return () => {
      questions.current++;
    };
  }, [read]);

  async function choose(isQuoted: boolean) {
    if (choice !== null) return;
    const mine = ++asked.current;
    setChoice(isQuoted);
    setFailed(false);
    const { data } = await quoteMessages(isQuoted);
    if (mine !== asked.current) return;
    if (data !== null) {
      session.update(data);
      setChoice(null);
      return;
    }
    // It may be stored although no answer has arrived. Believing the wrong thing here would show messages to others.
    const now = await readMe();
    if (isOlder(mine)) return;
    if (now.data !== null) session.update(now.data);
    else setRead(false);
    setFailed(now.data?.push_preview_enabled !== isQuoted);
    setChoice(null);
  }

  const stored = isRead && current.status === 'signedIn' ? current.user.push_preview_enabled : null;
  return {
    /** Null while nobody knows. */
    isQuoted: choice ?? stored,
    isBusy: choice !== null,
    hasFailed,
    choose: (isQuoted: boolean) => void choose(isQuoted),
    retry: () => {
      setFailed(false);
      void read();
    },
  };
}
