import { randomBytes } from 'node:crypto';
import { expect, type APIRequestContext, type Page, type Request } from '@playwright/test';

const mailpit = process.env.CHATCORE_MAILPIT_URL ?? 'http://localhost:8025';

export function invent() {
  const id = randomBytes(6).toString('hex');
  return {
    email: `e2e-${id}@example.test`,
    password: `a long sentence ${id}`,
    name: `Ngọc Ánh ${id}`,
    username: `e2e_${id}`,
  };
}
export type Account = ReturnType<typeof invent>;

/** The newest link to this page in an email. It arrives a moment after the request for it. */
export async function linkFor(
  request: APIRequestContext,
  email: string,
  page: 'verify-email' | 'reset-password' = 'verify-email',
) {
  let link = '';
  await expect(async () => {
    const found = (await (
      await request.get(`${mailpit}/api/v1/search?query=to:${email}`)
    ).json()) as { messages: { ID: string }[] };
    link = '';
    for (const { ID } of found.messages) {
      const mail = (await (await request.get(`${mailpit}/api/v1/message/${ID}`)).json()) as {
        Text: string;
      };
      link ||= new RegExp(`\\S+/${page}#token=\\S+`).exec(mail.Text)?.[0] ?? '';
    }
    expect(link).not.toBe('');
  }).toPass({ timeout: 15_000 });
  return link;
}

/** An account that is ready to sign in, made without the browser. */
export async function register(request: APIRequestContext): Promise<Account> {
  const account = invent();
  const { email, password, name, username } = account;
  const registered = await request.post('/v1/auth/register', { data: { email, locale: 'en' } });
  expect(registered.status()).toBe(202);
  const token = (await linkFor(request, email)).split('#token=')[1];
  const completed = await request.post('/v1/auth/verify-email', {
    data: { token, password, display_name: name, username },
  });
  expect(completed.status()).toBe(204);
  return account;
}

export async function signIn(page: Page, { email, password }: Account) {
  await page.goto('/');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expectSignedIn(page);
}

export const expectSignedIn = (page: Page) => expect(settings(page)).toBeVisible();

export const settings = (page: Page) => page.getByRole('button', { name: 'Settings' });
/** Status, password, language, theme and sign-out are in the settings menu. */
export async function choose(page: Page, name: string) {
  await settings(page).click();
  await page.getByRole('group', { name: 'Settings' }).getByText(name).click();
}
export const signOut = (page: Page) => choose(page, 'Sign out');

export const expectSignedOut = (page: Page) =>
  expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible();

/** A session of its own, next to the one of the browser. */
export async function tokenOf(request: APIRequestContext, { email, password }: Account) {
  const answer = await request.post('/v1/auth/login', {
    data: { email, password, device: { name: 'Test' } },
  });
  const { access_token: token } = (await answer.json()) as { access_token: string };
  return { Authorization: `Bearer ${token}` };
}

/**
 * Until nothing in the page has changed for 20 frames. Frames and not milliseconds: on a slow machine they take longer, as
 * does what the page still has to do.
 */
export async function atRest(page: Page) {
  await expect(async () => {
    const isStill = await page.evaluate(async () => {
      let changes = 0;
      const observer = new MutationObserver(() => changes++);
      observer.observe(document.body, { subtree: true, childList: true, characterData: true });
      for (let frame = 0; frame < 20; frame++) await new Promise(requestAnimationFrame);
      observer.disconnect();
      return changes === 0;
    });
    expect(isStill).toBe(true);
  }).toPass({ intervals: [0], timeout: 15_000 });
}

/**
 * Opens a conversation and waits until its first sync is over. What arrives before that counts as new, and the list goes
 * to another place once more when it ends. Not for tests that hold back what the sync asks for.
 */
export async function openConversation(page: Page, id: string, query = '') {
  // Also one that fails is over.
  const answered = (part: string) =>
    new Promise<void>((resolve) => {
      const see = (request: Request) => {
        if (!request.url().includes(part)) return;
        page.off('requestfinished', see);
        page.off('requestfailed', see);
        resolve();
      };
      page.on('requestfinished', see);
      page.on('requestfailed', see);
    });
  // Those that the page before has asked for end with it.
  await page.goto('about:blank');
  const synced = [answered('/v1/sync/inbox'), answered(`/v1/conversations/${id}/messages?`)];
  await page.goto(`/c/${id}${query}`);
  await expect(page.getByRole('textbox', { includeHidden: true })).toBeAttached();
  await Promise.all(synced);
  await atRest(page);
}

/** Two people with an open 1-1, each in a browser of their own. */
export async function meet(request: APIRequestContext) {
  const [anh, thu] = [await register(request), await register(request)];
  const [token, tokenOfThu] = [await tokenOf(request, anh), await tokenOf(request, thu)];
  const found = await request.get(`/v1/users/lookup?username=${thu.username}`, { headers: token });
  const { id: thuId } = (await found.json()) as { id: string };
  const opened = await request.post('/v1/conversations/direct', {
    headers: token,
    data: { user_id: thuId },
  });
  const { id } = (await opened.json()) as { id: string };
  const say = async (text: string, headers = tokenOfThu) => {
    const sent = await request.post(`/v1/conversations/${id}/messages`, {
      headers,
      data: { client_msg_id: crypto.randomUUID(), type: 'text', content: [{ type: 'text', text }] },
    });
    expect(sent.status()).toBe(201);
  };
  const openAs = async (target: Page, who: typeof anh) => {
    await signIn(target, who);
    await openConversation(target, id);
    await expect(target.getByRole('textbox')).toBeVisible();
  };
  return { id, anh, thu, say, openAs };
}

/** What this browser has stored of a conversation, in the order of seq. */
export const stored = (page: Page, id: string) =>
  page.evaluate(async (conversation) => {
    const { name = '' } =
      (await indexedDB.databases()).find((each) => each.name?.startsWith('chat-core.data.')) ?? {};
    return new Promise<string[]>((resolve) => {
      const opening = indexedDB.open(name);
      opening.onsuccess = () => {
        const all = opening.result
          .transaction('messages')
          .objectStore('messages')
          .getAll(IDBKeyRange.bound([conversation, 0], [conversation, Infinity]));
        all.onsuccess = () => {
          opening.result.close();
          resolve(
            (all.result as { seq: number; id: string }[]).map(
              (message) => `${String(message.seq)} ${message.id}`,
            ),
          );
        };
      };
    });
  }, id);
