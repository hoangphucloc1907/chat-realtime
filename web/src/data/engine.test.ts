import { Dexie } from 'dexie';
import { afterEach, expect, test, vi } from 'vitest';
import { session } from '../api/session';
import { deleteStores, LocalStore } from '../sync/store';
import { ME, noContent, serve, signedIn } from '../test/server';
import { deleteStoresWithoutSession } from './engine';

const stops: (() => void)[] = [];
afterEach(async () => {
  for (const stop of stops.splice(0)) stop();
  await deleteStores();
});

const names = async () =>
  (await Dexie.getDatabaseNames()).filter((name) => name.startsWith('chat-core.data.'));

async function signIn() {
  serve({ 'POST /v1/auth/refresh': () => signedIn(), 'POST /v1/auth/logout': noContent });
  stops.push(session.start(), deleteStoresWithoutSession());
  await session.refresh();
  const store = new LocalStore(ME);
  await store.open();
  return store;
}

test('signing out deletes the local store', async () => {
  await signIn();
  await session.signOut();
  await vi.waitFor(async () => {
    expect(await names()).toEqual([]);
  });
  expect(localStorage.getItem('chat-core.visit')).toBeNull();
});

test('a tab that learns late of a sign-out leaves the data of the next visit alone', async () => {
  const store = await signIn();
  // Another tab has signed out and in again, while this one was asleep.
  localStorage.setItem('chat-core.visit', 'the next one');
  const otherTab = new BroadcastChannel('chat-core.session');
  otherTab.postMessage('signed-out');
  await vi.waitFor(() => {
    expect(session.current().status).toBe('signedOut');
  });
  await new Promise((resolve) => setTimeout(resolve, 50));
  otherTab.close();
  expect(store.isOpen()).toBe(true);
  expect(await names()).toHaveLength(1);
  expect(localStorage.getItem('chat-core.visit')).toBe('the next one');
  store.close();
});
