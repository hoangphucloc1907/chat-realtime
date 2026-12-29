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

/** So long the details wait for more news before they ask again, in milliseconds. */
const PAUSE = 1_000;

/** What is known here about one message. It changes when the answer of the server would be another one. */
function knownOf(seq: number, receipts: Receipts | undefined): string {
  const people = Object.entries(receipts?.people ?? {})
    .filter(([, { delivered }]) => delivered >= seq)
    .map(([id, { read }]) => `${id} ${String(read >= seq)}`);
  return JSON.stringify([receipts?.version, people, receipts?.counts?.[seq]]);
}

/** Who has received and who has read a message (FR-061), asked again when somebody else does. */
export function useMessageReceipts(
  { id, conversation_id: conversation, seq }: Message,
  receipts: Receipts | undefined,
) {
  const [answer, setAnswer] = useState<MessageReceipts | null>(null);
  const [hasFailed, setFailed] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const hasAnswer = useRef(false);
  const known = knownOf(seq, receipts);

  useEffect(() => {
    let isCurrent = true;
    const read = async () => {
      const { data } = await readMessageReceipts(conversation, id);
      if (!isCurrent) return;
      // What is on screen stays when asking again fails.
      setFailed(data === null);
      if (data === null) return;
      hasAnswer.current = true;
      setAnswer(data);
    };
    const timer = setTimeout(() => void read(), hasAnswer.current ? PAUSE : 0);
    return () => {
      isCurrent = false;
      clearTimeout(timer);
    };
  }, [conversation, id, known, attempt]);

  return {
    answer,
    hasFailed: hasFailed && answer === null,
    retry: () => {
      setFailed(false);
      setAttempt(attempt + 1);
    },
  };
}
