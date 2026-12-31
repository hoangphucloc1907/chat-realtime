import { canTakeTurns } from '../shared/tabs';

/**
 * ASSUMPTION: how long a tab waits for its turn before it asks whether the one that has it is still there, and how long
 * for the answer. After two questions without an answer it takes the turn, at most 25 s after the last sign of life.
 * Together with a last ping that was 25 s before that, it is less than the 60 s after which the gateway closes a silent
 * connection (realtime-protocol §8).
 */
export const PATIENCE = 10_000;
export const ANSWER = 5_000;
const QUESTIONS = 2;

export interface TurnNews {
  type: 'ask' | 'held';
  name: string;
}

/**
 * One tab at a time for each name (Web Locks). The browser passes a turn on when a tab closes or crashes. A tab that it
 * has frozen keeps the turn without doing anything, so whoever waits asks, and takes it if nobody answers. So a turn can
 * be lost, and what is done with it has to be safe when two tabs do it for a moment.
 */
export function createTurns(tell: (news: TurnNews) => void) {
  const held = new Map<string, AbortController>();
  /** For each name for which this tab waits: how to hear that somebody has the turn, and how to stop waiting. */
  const waiting = new Map<string, { hear: () => void; withdraw: () => void }>();
  let isClosed = false;
  let rest: { isOver: Promise<void>; end: () => void } | null = null;

  /**
   * Does the work once it is the turn of this tab, and again when the turn was lost before the work was done. The signal
   * says that it is lost.
   */
  async function take(name: string, work: (lost: AbortSignal) => Promise<void>): Promise<void> {
    let isDone = false;
    while (!isDone && !isClosed) {
      if (rest !== null) await rest.isOver;
      else isDone = await waitFor(name, work);
    }
  }

  /** False when the work has to be done again. */
  async function waitFor(name: string, work: (lost: AbortSignal) => Promise<void>) {
    const queue = new AbortController();
    const turn = new AbortController();
    const state = { hasBegun: false, isDone: false };
    let timer: ReturnType<typeof setTimeout> | undefined;
    const run = async () => {
      state.hasBegun = true;
      clearTimeout(timer);
      waiting.delete(name);
      if (isClosed || rest !== null) return;
      held.set(name, turn);
      tell({ type: 'held', name });
      const isLost = new Promise<void>((resolve) => {
        turn.signal.addEventListener('abort', () => {
          resolve();
        });
      });
      try {
        await Promise.race([work(turn.signal), isLost]);
        state.isDone = !turn.signal.aborted;
      } catch {
        state.isDone = true; // It has failed. Doing it again would not help.
      }
      if (held.get(name) === turn) held.delete(name);
    };
    if (!canTakeTurns()) {
      await run(); // Every tab does its own.
      return state.isDone;
    }

    const stolen: Promise<void>[] = [];
    // Timers that begin with a message are not slowed down in a tab in the background, those in a long chain are.
    const wait = (milliseconds: number, questions: number) => {
      clearTimeout(timer);
      timer = setTimeout(() => {
        if (questions === QUESTIONS) {
          stolen.push(navigator.locks.request(name, { steal: true }, run));
          queue.abort();
          return;
        }
        tell({ type: 'ask', name });
        // Not all who wait at the same moment.
        wait(ANSWER * (1 + Math.random() / 2), questions + 1);
      }, milliseconds);
    };
    waiting.set(name, {
      hear: () => {
        if (stolen.length === 0) wait(PATIENCE, 0);
      },
      withdraw: () => {
        clearTimeout(timer);
        queue.abort();
      },
    });
    wait(PATIENCE, 0);
    // Not when both are granted at the same moment.
    const runUnlessTaken = () => (stolen.length === 0 ? run() : Promise.resolve());
    await navigator.locks
      .request(name, { signal: queue.signal }, runUnlessTaken)
      .catch(() => undefined);
    clearTimeout(timer);
    await Promise.allSettled(stolen);
    // Rejected although it had begun: another tab has taken the turn.
    turn.abort();
    // The browser has no locks for a page that is closing: then there is nothing to wait for.
    return state.isDone || !(state.hasBegun || queue.signal.aborted);
  }

  function leaveAll() {
    for (const turn of [...held.values()]) turn.abort();
    held.clear();
    for (const { withdraw } of [...waiting.values()]) withdraw();
    waiting.clear();
  }

  return {
    take,
    hear({ type, name }: TurnNews) {
      if (type === 'held') waiting.get(name)?.hear();
      else if (held.has(name)) tell({ type: 'held', name });
    },
    /** The browser is about to stop this page: others go on at once, and this tab gets in line again afterwards. */
    pause() {
      if (rest !== null) return;
      let end: () => void = () => undefined;
      const isOver = new Promise<void>((resolve) => {
        end = resolve;
      });
      rest = { isOver, end };
      leaveAll();
    },
    resume() {
      rest?.end();
      rest = null;
    },
    close() {
      isClosed = true;
      leaveAll();
      rest?.end();
    },
  };
}
export type Turns = ReturnType<typeof createTurns>;
