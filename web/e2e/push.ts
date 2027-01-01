import type { Page } from '@playwright/test';

/**
 * A browser with notifications that does what a test says. The Chromium of Playwright has no push service, and nobody can
 * click its question. Everything of ours is real: the page, the worker, the API. What the browser keeps, it keeps in
 * `localStorage`, so it is there after a reload and the same in all tabs.
 *
 * `allow` and `block` answer the question at once; `wait` leaves it open until `answer` is called.
 */
export async function withPush(page: Page, onAsk: 'allow' | 'block' | 'wait' = 'allow') {
  await page.addInitScript((how) => {
    const KEY = 'test.push';
    interface Kept {
      permission: NotificationPermission;
      subscription: { endpoint: string; p256dh: string; auth: string; key: string } | null;
      asked: number;
    }
    const read = (): Kept =>
      JSON.parse(
        localStorage.getItem(KEY) ?? '{"permission":"default","subscription":null,"asked":0}',
      ) as Kept;
    const write = (next: Partial<Kept>) => {
      localStorage.setItem(KEY, JSON.stringify({ ...read(), ...next }));
    };
    const text = (bytes: Uint8Array) =>
      btoa(String.fromCharCode(...bytes))
        .replaceAll('+', '-')
        .replaceAll('/', '_')
        .replaceAll('=', '');
    const bytes = (base64url: string) =>
      Uint8Array.from(atob(base64url.replaceAll('-', '+').replaceAll('_', '/')), (character) =>
        character.charCodeAt(0),
      );

    let answer: ((permission: NotificationPermission) => void) | null = null;
    Object.assign(window, {
      testPush: {
        answer: (permission: NotificationPermission) => {
          write({ permission });
          answer?.(permission);
        },
        set: write,
        read,
      },
    });
    Object.defineProperty(Notification, 'permission', { get: () => read().permission });
    Object.defineProperty(Notification, 'requestPermission', {
      value: () => {
        write({ asked: read().asked + 1 });
        if (read().permission !== 'default') return Promise.resolve(read().permission);
        if (how !== 'wait') {
          const permission = how === 'allow' ? 'granted' : 'denied';
          write({ permission });
          return Promise.resolve(permission);
        }
        return new Promise<NotificationPermission>((resolve) => {
          answer = resolve;
        });
      },
    });
    const found = () => {
      const kept = read().subscription;
      if (kept === null || read().permission !== 'granted') return null;
      const { endpoint, p256dh, auth, key } = kept;
      return {
        endpoint,
        options: { userVisibleOnly: true, applicationServerKey: bytes(key).buffer },
        toJSON: () => ({ endpoint, expirationTime: null, keys: { p256dh, auth } }),
        unsubscribe: () => {
          write({ subscription: null });
          return Promise.resolve(true);
        },
      };
    };
    PushManager.prototype.getSubscription = () =>
      Promise.resolve(found() as unknown as PushSubscription | null);
    PushManager.prototype.subscribe = async (options) => {
      if (read().permission !== 'granted') throw new DOMException('', 'NotAllowedError');
      const pair = await crypto.subtle.generateKey({ name: 'ECDH', namedCurve: 'P-256' }, true, [
        'deriveBits',
      ]);
      const raw = new Uint8Array(await crypto.subtle.exportKey('raw', pair.publicKey));
      write({
        subscription: {
          // The environment of the tests allows only this host (CHATCORE_PUSH_HOSTS), and it cannot exist (RFC 6761). One
          // that allows the real push services refuses it, so the tests fail there instead of sending something.
          endpoint: `https://push.invalid/${crypto.randomUUID()}`,
          p256dh: text(raw),
          auth: text(crypto.getRandomValues(new Uint8Array(16))),
          key: text(new Uint8Array(options?.applicationServerKey as ArrayBuffer)),
        },
      });
      return found() as unknown as PushSubscription;
    };
  }, onAsk);

  interface TestPush {
    answer: (permission: NotificationPermission) => void;
    set: (next: object) => void;
    read: () => {
      permission: NotificationPermission;
      subscription: { endpoint: string } | null;
      asked: number;
    };
  }
  return {
    /** The answer to a question that waits. */
    answer: (permission: NotificationPermission) =>
      page.evaluate((given) => {
        (window as unknown as { testPush: TestPush }).testPush.answer(given);
      }, permission),
    /** What the browser does by itself, or its settings. */
    set: (next: { permission?: NotificationPermission; subscription?: null }) =>
      page.evaluate((given) => {
        (window as unknown as { testPush: TestPush }).testPush.set(given);
      }, next),
    read: () => page.evaluate(() => (window as unknown as { testPush: TestPush }).testPush.read()),
  };
}

/** What somebody does who was away for a moment. */
export const comeBack = (page: Page) =>
  page.evaluate(() => document.dispatchEvent(new Event('visibilitychange')));
