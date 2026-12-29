import { useEffect, useRef, useState } from 'react';
import { readMessageReceipts, type Message, type MessageReceipts } from '../api/messages';
import type { Receipts } from '../sync/core/receipts';

export {
  readersOf,
  stateOf,
  type Readers,
  type Receipts,
  type ReceiptState,
} from '../sync/core/receipts';

/** So long the details wait after news before they ask, in milliseconds: many people may read at once. */
const PAUSE = 1_000;
/** And without news: nobody tells about oneself, nor in a large group about messages of others. */
const EVERY = 5_000;

/** What is known here about one message. It changes when the answer of the server would be another one. */
function knownOf(seq: number, receipts: Receipts | undefined): string {
  const people = Object.entries(receipts?.people ?? {})
    .filter(([, { delivered }]) => delivered >= seq)
    .map(([id, { read }]) => `${id} ${String(read >= seq)}`);
  return JSON.stringify([receipts?.version, people, receipts?.counts?.[seq]]);
}

/** Who has received and who has read a message (FR-061), as long as somebody looks at it. One request at a time. */
export function useMessageReceipts(
  { id, conversation_id: conversation, seq }: Message,
  receipts: Receipts | undefined,
) {
  const [answer, setAnswer] = useState<MessageReceipts | null>(null);
  const [failure, setFailure] = useState<'failed' | 'missing' | null>(null);
  const [attempt, setAttempt] = useState(0);
  const known = knownOf(seq, receipts);
  const newest = useRef(known);
  const onNews = useRef<() => void>(undefined);

  useEffect(() => {
    let isOpen = true;
    let isAsking = false;
    let isSoon = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const wait = (time: number) => {
      clearTimeout(timer);
      isSoon = time === PAUSE;
      timer = setTimeout(() => void ask(), time);
    };
    const ask = async () => {
      isAsking = true;
      const before = newest.current;
      const { data, problem } = await readMessageReceipts(conversation, id);
      isAsking = false;
      if (!isOpen) return;
      // What is on screen stays when asking again fails; the next attempt comes by itself.
      const isMissing = problem?.code === 'not_found';
      setFailure(isMissing ? 'missing' : problem === null ? null : 'failed');
      if (data !== null) setAnswer(data);
      // The feature is off, or there is no access any more. Asking again would not help.
      if (isMissing) return;
      wait(newest.current === before ? EVERY : PAUSE);
    };
    onNews.current = () => {
      // More news does not put it off.
      if (!isAsking && !isSoon) wait(PAUSE);
    };
    void ask();
    return () => {
      isOpen = false;
      clearTimeout(timer);
    };
  }, [conversation, id, attempt]);

  useEffect(() => {
    if (newest.current === known) return;
    newest.current = known;
    onNews.current?.();
  }, [known]);

  return {
    answer,
    failure: answer === null ? failure : null,
    retry: () => {
      setFailure(null);
      setAttempt(attempt + 1);
    },
  };
}
