import type { Problem } from '../api/problem';
import { larger, type Reached } from './core/receipts';

/** ADR-0010 §1: so long after a report the next one about the same conversation may follow. */
const PAUSE = 1_000;
/** realtime-protocol §5. */
const MOST_ITEMS = 50;
/** ASSUMPTION: half of what the gateway accepts in a second (§12), so that there is room for the other frames. */
const MOST_FRAMES = 10;

interface ReportsOptions {
  isActive: () => boolean;
  /** `off`: the server takes no reports (messaging.receipts). `rest`: there is no WebSocket. */
  way: () => 'socket' | 'rest' | 'off';
  send: (type: 'ack_delivered' | 'mark_read', data: object) => void;
  post: (id: string, reached: Reached) => Promise<Problem | null>;
}

/**
 * Tells the server what this user has received and read: at once, then at most once per second and conversation, and always
 * the last one. What is lost here is not lost for good: the next sync compares the pointers of the server with those in the
 * store and reports them again.
 */
export function createReports({ isActive, way, send, post }: ReportsOptions) {
  const waiting = new Map<string, Reached>();
  const sent = new Map<string, Reached>();
  const sentAt = new Map<string, number>();
  /** Conversations for which the server answers 404, until there is a WebSocket. */
  const refused = new Set<string>();
  let timer: ReturnType<typeof setTimeout> | undefined;
  let isPosting = false;
  let notBefore = 0;

  /** `isAgain`: the server has said that it knows less. */
  function report(id: string, reached: Reached, isAgain = false) {
    if (isAgain) sent.delete(id);
    const before = sent.get(id);
    const now = larger(before, reached);
    if (now.delivered === (before?.delivered ?? 0) && now.read === (before?.read ?? 0)) return;
    waiting.set(id, larger(waiting.get(id), reached));
    flush();
  }

  /** `isLast`: the page is closing, so nothing can wait for its turn. */
  function flush(isLast = false) {
    clearTimeout(timer);
    timer = undefined;
    if (!isActive() || waiting.size === 0) return;
    const now = Date.now();
    const isDue = ([id]: [string, Reached]) => {
      const passed = now - (sentAt.get(id) ?? -Infinity);
      return isLast || passed >= PAUSE || passed < 0; // The clock was put back.
    };
    // What somebody has read matters more than what has only arrived.
    const due = [...waiting]
      .filter(isDue)
      .sort(([, a], [, b]) => Number(b.read > 0) - Number(a.read > 0));
    switch (way()) {
      case 'off':
        waiting.clear();
        return;
      case 'socket':
        sendAll(due);
        break;
      case 'rest':
        if (isLast) for (const [id, reached] of due) void post(id, reached);
        else if (!isPosting && now >= notBefore) void postNext(due);
        break;
    }
    if (waiting.size > 0) timer = setTimeout(flush, PAUSE);
  }

  function taken(id: string, reached: Reached) {
    waiting.delete(id);
    sent.set(id, larger(sent.get(id), reached));
    sentAt.set(id, Date.now());
  }

  function sendAll(due: [string, Reached][]) {
    const reads = due.filter(([, { read }]) => read > 0).slice(0, MOST_FRAMES);
    for (const [id, { read }] of reads) send('mark_read', { conversation_id: id, seq: read });
    const later = new Set(
      due
        .filter(([, { read }]) => read > 0)
        .slice(MOST_FRAMES)
        .map(([id]) => id),
    );
    // Reading includes having received (BR-014).
    const arrived = due
      .filter(([id, { delivered, read }]) => delivered > read && !later.has(id))
      .slice(0, MOST_ITEMS);
    if (arrived.length > 0) {
      send('ack_delivered', {
        items: arrived.map(([id, { delivered }]) => ({ conversation_id: id, seq: delivered })),
      });
    }
    for (const [id, reached] of [...reads, ...arrived]) taken(id, reached);
  }

  /** One after the other, because each is a request that counts towards the same limit as a sync. */
  async function postNext(due: [string, Reached][]) {
    const next = due.find(([id]) => !refused.has(id));
    for (const id of refused) waiting.delete(id);
    if (next === undefined) return;
    const [id, reached] = next;
    isPosting = true;
    taken(id, reached);
    const problem = await post(id, reached);
    isPosting = false;
    if (problem === null) return;
    sent.delete(id);
    if (problem.code === 'not_found') refused.add(id);
    if (problem.code !== 'rate_limited') return; // The next sync brings it again.
    notBefore = Date.now() + (problem.retryAfterSeconds ?? 0) * 1_000;
    waiting.set(id, larger(waiting.get(id), reached));
    timer ??= setTimeout(flush, PAUSE);
  }

  /** What was said is over: signed out, or the server was restored and has other numbers. */
  function forget() {
    clearTimeout(timer);
    timer = undefined;
    for (const each of [waiting, sent, sentAt, refused]) each.clear();
  }

  return {
    report,
    flush,
    forget,
    /** There is a new WebSocket. */
    startAgain() {
      refused.clear();
      flush();
    },
  };
}
