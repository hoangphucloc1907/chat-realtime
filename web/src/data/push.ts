import { useSyncExternalStore } from 'react';
import { deleteSubscription, pushKey, quoteMessages, storeSubscription } from '../api/push';
import type { Problem } from '../api/problem';
import { session } from '../api/session';
import { mustBeInstalled } from '../shared/platform';
import { readPreference, removePreference, savePreference } from '../shared/preferences';
import { withLock } from '../shared/tabs';

/**
 * Whether this browser receives notifications (FR-080, flow F10). The browser, the server and this page can disagree: the
 * permission was taken away, the browser has replaced its subscription, the server has another key. So nothing of it is
 * believed from memory; `check` looks at all of them and repairs what it can without asking.
 */
export type PushStatus =
  /** Nobody has looked yet. */
  | 'unknown'
  /** The server could not be asked. */
  | 'failed'
  /** The server sends none, so nothing about them is offered. */
  | 'none'
  | 'unsupported'
  /** iPhone or iPad, not opened from the home screen. */
  | 'install'
  /** The user has to allow them in the settings of the browser. */
  | 'blocked'
  /** They were on, and the browser has taken the permission away by itself. */
  | 'lost'
  | 'off'
  | 'on';

export interface PushState {
  status: PushStatus;
  /** `asking`: the browser asks the user. */
  busy: 'asking' | 'turningOn' | 'turningOff' | null;
  /** Why the last change did not work. */
  problem: Problem | null;
}

/** Whom the user has just written to. */
export interface Writing {
  name: string;
  isGroup: boolean;
}

export type Answer = 'on' | 'hidden' | 'refused' | 'declined';

export interface Question {
  /** The question stands above the own name from the first own message on, until it is answered. */
  about: Writing | null;
  /** What was answered, for a moment. */
  said: Answer | null;
  /** What messages say is being hidden; `failed`: that did not work. */
  hiding: 'no' | 'running' | 'failed';
}

/** Where somebody turns them on: in the question above the own name, or in the settings. */
export type Place = 'question' | 'settings';

const LOCK = 'chat-core.push';
/** ASSUMPTION: what the server has confirmed stays true for so long, unless somebody looks at the settings. */
const TRUSTED = 60 * 60_000;
const START: PushState = { status: 'unknown', busy: null, problem: null };
const QUIET: Question = { about: null, said: null, hiding: 'no' };

const bytesOf = (base64url: string) =>
  Uint8Array.from(atob(base64url.replaceAll('-', '+').replaceAll('_', '/')), (character) =>
    character.charCodeAt(0),
  );

function isSameKey(subscription: PushSubscription, key: string) {
  const used = subscription.options.applicationServerKey;
  if (used === null) return true; // The browser does not say.
  const [one, other] = [new Uint8Array(used), bytesOf(key)];
  return one.length === other.length && one.every((byte, at) => byte === other[at]);
}

const canPush = () =>
  'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window;

/** ASSUMPTION. Everything here holds a lock of all tabs, so nothing may take for ever: neither the browser nor its push service. */
const PATIENCE = 20_000;
async function inTime<Value>(work: Promise<Value>, milliseconds = PATIENCE): Promise<Value> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const end = new Promise<never>((_, reject) => {
    timer = setTimeout(() => {
      reject(new Error('The browser does not answer'));
    }, milliseconds);
  });
  return Promise.race([work, end]).finally(() => {
    clearTimeout(timer);
  });
}

/**
 * The worker, also while it is still being registered, as on the first visit. Undefined when that does not work, as in a
 * private window of Firefox.
 */
async function registration(): Promise<ServiceWorkerRegistration | undefined> {
  if (!('serviceWorker' in navigator)) return undefined;
  const { serviceWorker } = navigator;
  const found = await serviceWorker.getRegistration().catch(() => undefined);
  return found ?? (await inTime(serviceWorker.ready, 10_000).catch(() => undefined));
}

const subscriptionOf = (worker: ServiceWorkerRegistration | undefined) =>
  worker === undefined ? Promise.resolve(null) : inTime(worker.pushManager.getSubscription());

/** Whether the browser receives nothing any more. */
const end = async (subscription: PushSubscription | null) =>
  subscription === null || inTime(subscription.unsubscribe()).catch(() => false);

const queryPermission = async () => {
  if (!('permissions' in navigator)) return null;
  return navigator.permissions.query({ name: 'notifications' }).catch(() => null);
};

export function createPush() {
  let state = START;
  let question = QUIET;
  /** Of the subscription at the server, once it has confirmed it. */
  let storedId: string | null = null;
  let known: { key: string; endpoint: string | null; at: number } | null = null;
  /** Another question or another person makes late answers worthless. */
  let attempt = 0;
  const listeners = new Set<() => void>();

  const tell = () => {
    for (const listener of listeners) listener();
  };
  function change(next: Partial<PushState>) {
    state = { ...state, ...next };
    tell();
  }
  function say(next: Partial<Question>) {
    question = { ...question, ...next };
    tell();
  }

  const userId = () => {
    const now = session.current();
    return now.status === 'signedIn' ? now.user.id : null;
  };
  /** Who has turned them on in this browser; an ID, nothing else. */
  const owner = () => readPreference('push-owner');

  /** What is there now. Repairs without asking; never asks for the permission. */
  async function look(
    user: string,
    isThorough: boolean,
  ): Promise<Pick<PushState, 'status'> & Partial<PushState>> {
    if (isThorough || known === null || Date.now() - known.at > TRUSTED) {
      const { data, problem } = await pushKey();
      if (problem !== null) return { status: problem.status === 404 ? 'none' : 'failed' };
      known = { key: data, endpoint: null, at: Date.now() };
    }
    if (mustBeInstalled()) return { status: 'install' };
    const worker = canPush() ? await registration() : undefined;
    if (worker === undefined) return { status: 'unsupported' };
    const isOwner = owner() === user;
    if (Notification.permission === 'denied') return { status: 'blocked' };
    if (Notification.permission !== 'granted') return { status: isOwner ? 'lost' : 'off' };

    const found = await subscriptionOf(worker);
    if (!isOwner) {
      // Of somebody else who has used this browser: their messages must not appear here any more (EVT-004).
      await end(found);
      return { status: 'off' };
    }
    return subscribe(worker, known.key, found);
  }

  /** With the permission. Uses what the browser has, unless it is for another key. */
  async function subscribe(
    worker: ServiceWorkerRegistration,
    key: string,
    found: PushSubscription | null,
  ): Promise<Pick<PushState, 'status'> & Partial<PushState>> {
    let subscription = found;
    if (subscription !== null && !isSameKey(subscription, key)) {
      await end(subscription);
      subscription = null;
    }
    try {
      subscription ??= await inTime(
        worker.pushManager.subscribe({
          userVisibleOnly: true,
          applicationServerKey: bytesOf(key),
        }),
      );
    } catch {
      // The push service of the browser cannot be reached, or there is none.
      return { status: 'off', problem: { code: 'push.subscribe' } };
    }
    if (known?.endpoint !== subscription.endpoint) {
      const { data, problem } = await storeSubscription(subscription);
      if (problem !== null) return { status: 'failed', problem };
      storedId = data;
      known = { key, endpoint: subscription.endpoint, at: Date.now() };
    }
    return { status: 'on' };
  }

  /** When the app starts, and whenever somebody comes back to it; thorough where the answer is shown. */
  function check(isThorough = false): Promise<void> {
    const user = userId();
    if (user === null || state.busy !== null) return Promise.resolve();
    const mine = attempt;
    return withLock(LOCK, async () => {
      if (mine !== attempt) return;
      const next = await look(user, isThorough).catch((): Partial<PushState> => ({
        status: 'failed',
      }));
      if (mine === attempt) change({ problem: null, ...next });
    });
  }

  /**
   * Only from a click. Nothing may be waited for before the browser is asked: Safari allows the question only in the same
   * moment.
   */
  function turnOn(place: Place) {
    if (state.busy !== null) return;
    const asked =
      Notification.permission === 'granted'
        ? Promise.resolve<NotificationPermission>('granted')
        : Notification.requestPermission();
    const mine = ++attempt;
    change({
      busy: Notification.permission === 'granted' ? 'turningOn' : 'asking',
      problem: null,
    });
    say({ said: null, hiding: 'no' });
    void finish(mine, asked, place === 'question');
  }

  /** `isAnswer`: to the question above the own name, which says what came of it. The settings say it themselves. */
  async function finish(mine: number, asked: Promise<NotificationPermission>, isAnswer: boolean) {
    const before = state.status;
    const permission = await asked.catch((): NotificationPermission => 'default');
    const user = userId();
    // Declined, or signed out, while the question of the browser was open.
    if (mine !== attempt || user === null) return;
    if (permission === 'denied') {
      change({ status: 'blocked', busy: null });
      say({ about: null, said: isAnswer ? 'refused' : null });
      return;
    }
    if (permission !== 'granted') {
      // Closed without an answer.
      change({ status: before, busy: null });
      return;
    }
    change({ busy: 'turningOn' });
    const next = await withLock(LOCK, async () => {
      const [worker, key] = [await registration(), await pushKey()];
      if (worker === undefined) return { status: 'unsupported' as const };
      if (key.problem !== null) return { status: before, problem: key.problem };
      const found = await subscriptionOf(worker);
      // Nobody gets a subscription that somebody else has left behind.
      if (owner() !== user) await end(found);
      const result = await subscribe(worker, key.data, owner() === user ? found : null);
      // Declined meanwhile, or it did not work: nothing half done stays behind, neither here nor at the server.
      if (mine !== attempt || result.status !== 'on') await drop();
      return result;
    }).catch(() => ({ status: before, problem: { code: 'push.subscribe' } }));
    if (mine !== attempt) return;
    const isOn = next.status === 'on';
    if (isOn) {
      savePreference('push-owner', user);
      removePreference('push-declined');
    }
    // Whoever had them is still without them, and can try again.
    const without = before === 'lost' ? 'lost' : 'off';
    const status = isOn || next.status === 'unsupported' ? next.status : without;
    change({ problem: null, ...next, status, busy: null });
    if (isOn) say({ about: null, said: isAnswer ? 'on' : null });
  }

  /**
   * Works without a network, too: what this browser does not accept any more is worth nothing to the server. It is an
   * answer as well, so the question does not come again.
   */
  async function turnOff() {
    if (state.busy !== null) return;
    const mine = ++attempt;
    change({ busy: 'turningOff', problem: null });
    const isOff = await withLock(LOCK, drop);
    if (isOff) {
      removePreference('push-owner');
      savePreference('push-declined', 'yes');
    }
    if (mine !== attempt) return;
    say(QUIET);
    change(
      isOff ? { status: 'off', busy: null } : { busy: null, problem: { code: 'push.unsubscribe' } },
    );
  }

  /** Ends the subscription in the browser and at the server. Only with the lock. False when the browser did not do it. */
  async function drop() {
    const isGone = await end(await subscriptionOf(await registration()).catch(() => null));
    if (storedId !== null) void deleteSubscription(storedId);
    storedId = null;
    known = null;
    return isGone;
  }

  /** "No thanks" is final for this browser. */
  function decline() {
    attempt++;
    // Otherwise the browser would count as one that has lost its permission for ever.
    if (state.status === 'lost') removePreference('push-owner');
    savePreference('push-declined', 'yes');
    change({ status: state.status === 'lost' ? 'off' : state.status, busy: null, problem: null });
    say({ about: null, said: 'declined' });
  }

  /** The user has written to somebody, so they wait for an answer. */
  function wrote(about: Writing) {
    if (readPreference('push-declined') !== null || state.status === 'on') return;
    if (question.said === null) say({ about });
  }

  /** What it says stays until the answer is here, or a failure would go unnoticed. */
  async function hideContent() {
    if (question.hiding === 'running') return false;
    say({ hiding: 'running' });
    const { data } = await quoteMessages(false);
    if (data === null) {
      say({ said: 'on', hiding: 'failed' });
      return false;
    }
    session.update(data);
    say({ said: 'hidden', hiding: 'no' });
    return true;
  }

  /** Keeps it right until the page is closed. Returns how to stop. */
  function start() {
    let user: string | null = null;
    const onSession = () => {
      const now = session.current();
      const next = userId();
      if (now.status === 'signedOut') {
        // A session that ended by itself is no sign-out: the same person gets their notifications back with the next one.
        const isSignOut = user !== null && !now.ended;
        void leave(isSignOut);
      }
      if (next === user) return;
      user = next;
      attempt++;
      storedId = null;
      known = null;
      state = START;
      question = QUIET;
      tell();
      if (next !== null) void check();
    };
    const onReturn = () => {
      if (document.visibilityState === 'visible') void check();
    };
    // Allowed or blocked in the settings of the browser, which open above the page: it stays visible all the time.
    let permission: PermissionStatus | null = null;
    const onPermission = () => void check();
    void queryPermission().then((found) => {
      permission = found;
      permission?.addEventListener('change', onPermission);
    });
    const stop = session.subscribe(onSession);
    const onLine = () => {
      if (state.status === 'failed') void check();
    };
    document.addEventListener('visibilitychange', onReturn);
    addEventListener('online', onLine);
    onSession();
    return () => {
      stop();
      document.removeEventListener('visibilitychange', onReturn);
      removeEventListener('online', onLine);
      permission?.removeEventListener('change', onPermission);
      attempt++;
      state = START;
      question = QUIET;
    };
  }

  /** Nobody is signed in: nothing of the person before may appear, neither later nor still. */
  async function leave(isSignOut: boolean) {
    if (isSignOut) removePreference('push-owner');
    await withLock(LOCK, async () => {
      if (userId() !== null) return;
      const worker = canPush() ? await registration() : undefined;
      await end(await subscriptionOf(worker));
      for (const shown of (await worker?.getNotifications()) ?? []) shown.close();
    }).catch(() => undefined);
  }

  return {
    start,
    check,
    turnOn,
    turnOff,
    decline,
    wrote,
    hideContent,
    /** What was answered has been read. */
    hush: () => {
      if (question.hiding !== 'running') say(QUIET);
    },
    state: () => state,
    question: () => question,
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
  };
}

export const push = createPush();

export const usePush = () => useSyncExternalStore(push.subscribe, push.state);
export const usePushQuestion = () => useSyncExternalStore(push.subscribe, push.question);
