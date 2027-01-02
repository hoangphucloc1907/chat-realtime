import { expect, type APIRequestContext, type Page } from '@playwright/test';
import { register, signIn, tokenOf } from './account';
import { test } from './test';

// STORY-0409: about 1,000 messages arrive within seconds while the page is open, in front of the real servers.

const COUNT = 1_000;
/**
 * The goal is 3 s after the last message has arrived (ASSUMPTION, realtime-protocol §7). Five times that for a busy
 * machine; without the grouping of frames it took about 40 s on a fast one.
 */
const CAUGHT_UP = { timeout: 15_000 };

const log = (page: Page) => page.getByRole('log', { name: 'Messages' });
const bubble = (page: Page, text: string) => log(page).getByText(text, { exact: true });
const row = (page: Page, id: string) => page.getByRole('navigation').locator(`a[href="/c/${id}"]`);
const jump = (page: Page) => page.getByRole('button', { name: /new messages?$/ });

/** Anh in a browser, and two others who write in the same group. */
async function gather(page: Page, request: APIRequestContext) {
  const people = [await register(request), await register(request), await register(request)];
  const [anh, ...others] = people;
  if (anh === undefined) throw new Error('Nobody');
  const headers = await tokenOf(request, anh);
  const tokens: Awaited<ReturnType<typeof tokenOf>>[] = [];
  const ids: string[] = [];
  for (const other of others) {
    tokens.push(await tokenOf(request, other));
    const found = await request.get(`/v1/users/lookup?username=${other.username}`, { headers });
    ids.push(((await found.json()) as { id: string }).id);
  }
  const createGroup = async (title: string) => {
    const created = await request.post('/v1/conversations/groups', {
      headers,
      data: { title, member_ids: ids },
    });
    expect(created.status()).toBe(201);
    return ((await created.json()) as { id: string }).id;
  };
  const say = async (id: string, text: string, sender = 0) => {
    const sent = await request.post(`/v1/conversations/${id}/messages`, {
      headers: tokens[sender % tokens.length] ?? headers,
      data: { client_msg_id: crypto.randomUUID(), type: 'text', content: [{ type: 'text', text }] },
    });
    expect(sent.status()).toBe(201);
  };
  /** Ten at a time, so their order is that of the server; the last one comes after all others. */
  const flood = async (id: string, meanwhile?: (sent: number) => Promise<void>) => {
    for (let sent = 0; sent < COUNT - 10; sent += 10) {
      await Promise.all(
        Array.from({ length: 10 }, (_, index) => say(id, `Tin ${String(sent + index)}`, index)),
      );
      await meanwhile?.(sent);
    }
    for (let index = 0; index < 9; index++) await say(id, `Gần cuối ${String(index)}`, index);
    await say(id, 'Tin cuối cùng');
  };

  /** What the server has, oldest first. */
  const onServer = async (id: string) => {
    const all: { seq: number; id: string }[] = [];
    for (;;) {
      const after = String(all.at(-1)?.seq ?? 0);
      const answer = await request.get(
        `/v1/conversations/${id}/messages?after_seq=${after}&limit=100`,
        { headers },
      );
      const { items } = (await answer.json()) as { items: { seq: number; id: string }[] };
      if (items.length === 0) return all.map((message) => `${String(message.seq)} ${message.id}`);
      all.push(...items);
    }
  };
  await signIn(page, anh);
  const open = async (id: string) => {
    await page.goto(`/c/${id}`);
    await expect(page.getByRole('textbox')).toBeVisible();
  };
  return { createGroup, say, flood, onServer, open };
}

/** What this browser has stored of a conversation, in the order of seq. */
const stored = (page: Page, id: string) =>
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

/** Each message once and in order, in time: a question to the store waits for its turn, so a timeout alone says nothing. */
async function expectStored(page: Page, id: string, all: string[]) {
  const start = Date.now();
  await expect.poll(async () => (await stored(page, id)).length, CAUGHT_UP).toBe(all.length);
  expect(Date.now() - start).toBeLessThan(CAUGHT_UP.timeout);
  expect(await stored(page, id)).toEqual(all);
}

test.describe('about 1,000 messages within seconds', () => {
  test.setTimeout(150_000);

  test('an open conversation shows the last one soon, and has each of them once', async ({
    page,
    request,
  }) => {
    const { createGroup, say, flood, onServer, open } = await gather(page, request);
    const id = await createGroup('Nhóm đông');
    await say(id, 'Đầu tiên');
    await open(id);
    await expect(bubble(page, 'Đầu tiên')).toBeInViewport();
    await flood(id);
    await expect(bubble(page, 'Tin cuối cùng')).toBeInViewport(CAUGHT_UP);
    await expect(jump(page)).toBeHidden();
    expect(await stored(page, id)).toEqual(await onServer(id));
    await expect(row(page, id)).not.toContainText('unread', CAUGHT_UP);
  });

  test('somebody who reads further up stays there, and is told how many are new', async ({
    page,
    request,
  }) => {
    const { createGroup, say, flood, onServer, open } = await gather(page, request);
    const id = await createGroup('Nhóm đông');
    await say(id, 'Đầu tiên');
    await open(id);
    // What arrives before the first sync has ended is new, and the list would begin at its line instead of the end.
    await expect(bubble(page, 'Đầu tiên')).toBeInViewport();
    for (let count = 0; count < 40; count++) await say(id, `Trước ${String(count)}`);
    await expect(bubble(page, 'Trước 39')).toBeInViewport();
    await log(page).hover();
    await page.mouse.wheel(0, -900);
    await expect(bubble(page, 'Trước 39')).not.toBeInViewport();
    await page.waitForTimeout(500);
    const seen = await log(page).evaluate((element) => {
      const { top } = element.getBoundingClientRect();
      const first = [...element.querySelectorAll('p')].find(
        (each) => each.textContent.startsWith('Trước') && each.getBoundingClientRect().top > top,
      );
      return first?.textContent ?? '';
    });
    const place = async () => Math.round((await bubble(page, seen).boundingBox())?.y ?? NaN);
    const before = await place();
    await flood(id);
    await expect(jump(page)).toHaveText('99+ new messages');
    await expectStored(page, id, await onServer(id));
    expect(await place()).toBe(before);
    await expect(row(page, id)).toContainText('99+ unread messages');

    await jump(page).click();
    await expect(bubble(page, 'Tin cuối cùng')).toBeInViewport();
    await expect(row(page, id)).not.toContainText('unread', CAUGHT_UP);
  });

  test('another conversation stays usable, and the list counts them', async ({ page, request }) => {
    const { createGroup, say, flood, onServer, open } = await gather(page, request);
    const [busy, quiet] = [await createGroup('Nhóm đông'), await createGroup('Nhóm vắng')];
    await say(busy, 'Đầu tiên');
    await say(quiet, 'Ở đây yên tĩnh');
    // Its messages are stored, too, so all that arrives has to be.
    await open(busy);
    await expect(bubble(page, 'Đầu tiên')).toBeInViewport();
    await open(quiet);
    await expect(bubble(page, 'Ở đây yên tĩnh')).toBeInViewport();
    let mine = 0;
    await flood(busy, async (sent) => {
      if (sent % 300 !== 0) return;
      const text = `Của tôi ${String(++mine)}`;
      await page.getByRole('textbox').fill(text);
      await page.getByRole('textbox').press('Enter');
    });
    await expect(row(page, busy)).toContainText('Tin cuối cùng', CAUGHT_UP);
    await expect(row(page, busy)).toContainText('99+ unread messages');
    await expect(bubble(page, `Của tôi ${String(mine)}`)).toBeInViewport(CAUGHT_UP);
    await expect(log(page).getByText(/^Của tôi/)).toHaveCount(mine);
    await expectStored(page, busy, await onServer(busy));
  });

  test('a reload in the middle loses nothing', async ({ page, request }) => {
    const { createGroup, say, flood, onServer, open } = await gather(page, request);
    const id = await createGroup('Nhóm đông');
    await say(id, 'Đầu tiên');
    await open(id);
    await expect(bubble(page, 'Đầu tiên')).toBeInViewport();
    await flood(id, async (sent) => {
      if (sent === 500) await page.reload({ waitUntil: 'commit' });
    });
    await expect(row(page, id)).toContainText('Tin cuối cùng', CAUGHT_UP);
    await expectStored(page, id, await onServer(id));
  });
});
