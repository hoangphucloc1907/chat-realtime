/** The WebSocket of a tab, in the hands of the test. */
export class FakeSocket {
  static all: FakeSocket[] = [];
  sent: { type: string }[] = [];
  isClosed = false;
  onopen: (() => void) | null = null;
  onmessage: ((event: { data: string }) => void) | null = null;
  onclose: ((event: { code: number }) => void) | null = null;
  constructor(
    readonly url: string,
    readonly protocol: string,
  ) {
    FakeSocket.all.push(this);
  }
  send(text: string) {
    this.sent.push(JSON.parse(text) as { type: string });
  }
  close() {
    this.isClosed = true;
  }
  say(type: string, data: object = {}) {
    this.onmessage?.({
      data: JSON.stringify({ v: 1, type, ts: '2026-12-26T00:00:00Z', data }),
    });
  }
}

interface LockRequest {
  work: () => Promise<unknown>;
  resolve: (value: unknown) => void;
  reject: (reason: unknown) => void;
}

/** Web Locks as the specification says it, for tests: exclusive ones only. */
export function createLocks() {
  const held = new Map<string, LockRequest>();
  const queues = new Map<string, LockRequest[]>();
  const queueOf = (name: string) => {
    const queue = queues.get(name) ?? [];
    queues.set(name, queue);
    return queue;
  };
  function next(name: string) {
    if (held.has(name)) return;
    const request = queueOf(name).shift();
    if (request === undefined) return;
    held.set(name, request);
    const release = () => {
      if (held.get(name) !== request) return; // It was stolen.
      held.delete(name);
      next(name);
    };
    void Promise.resolve()
      .then(request.work)
      .then(request.resolve, request.reject)
      .finally(release);
  }
  return {
    request(
      name: string,
      ...rest:
        [LockRequest['work']] | [{ steal?: boolean; signal?: AbortSignal }, LockRequest['work']]
    ) {
      const work = rest.length === 1 ? rest[0] : rest[1];
      const { steal = false, signal } = rest.length === 1 ? {} : rest[0];
      return new Promise((resolve, reject) => {
        const request = { work, resolve, reject };
        if (steal) {
          held.get(name)?.reject(new DOMException('Stolen', 'AbortError'));
          held.delete(name);
          queueOf(name).unshift(request);
        } else queueOf(name).push(request);
        signal?.addEventListener('abort', () => {
          const queue = queueOf(name);
          if (!queue.includes(request)) return; // It has begun.
          queue.splice(queue.indexOf(request), 1);
          reject(signal.reason as Error);
        });
        next(name);
      });
    },
    clear() {
      held.clear();
      queues.clear();
    },
  };
}

/** The browser of this test has no Web Locks. The next test has them again. */
export function withoutTurns() {
  Reflect.deleteProperty(navigator, 'locks');
}

/** The BroadcastChannel of a tab. The test can freeze it: then nothing goes in or out, and nobody is told. */
export class FakeChannel extends EventTarget {
  static all: FakeChannel[] = [];
  private isFrozen = false;
  private readonly waiting: (() => void)[] = [];
  constructor(readonly name: string) {
    super();
    FakeChannel.all.push(this);
  }
  postMessage(data: unknown) {
    const post = () => {
      for (const other of FakeChannel.all) {
        if (other !== this && other.name === this.name) other.receive(structuredClone(data));
      }
    };
    if (this.isFrozen) this.waiting.push(post);
    else post();
  }
  private receive(data: unknown) {
    const hear = () => {
      void Promise.resolve().then(() => {
        if (FakeChannel.all.includes(this))
          this.dispatchEvent(new MessageEvent('message', { data }));
      });
    };
    if (this.isFrozen) this.waiting.push(hear);
    else hear();
  }
  freeze() {
    this.isFrozen = true;
  }
  thaw() {
    this.isFrozen = false;
    for (const each of this.waiting.splice(0)) each();
  }
  close() {
    FakeChannel.all = FakeChannel.all.filter((each) => each !== this);
  }
}
