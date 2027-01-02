import {
  expect,
  type APIRequestContext,
  type Browser,
  type Page,
  type Route,
  type WebSocketRoute,
} from '@playwright/test';
import { meet, openConversation, signIn, tokenOf } from './account';
import { test } from './test';

// STORY-0507, STORY-0508: what counts as read is what somebody has seen (FR-071), so a conversation opens where they
// stopped reading, also when the messages there are not stored yet.

const log = (page: Page) => page.getByRole('log', { name: 'Messages' });
const row = (page: Page) => page.getByRole('navigation').getByRole('link').first();
const bubble = (page: Page, text: string) => log(page).getByText(text, { exact: true });
const line = (page: Page) => log(page).getByText(/new messages?$/);
const jump = (page: Page) => page.getByRole('button', { name: /new messages?$/ });
const LIVE = { timeout: 8_000 };
/** Longer than a report waits for its turn, and the frames after it. */
const REPORTED = 2_000;

const isAtEnd = (page: Page) =>
  log(page).evaluate(
    (element) => element.scrollHeight - element.scrollTop - element.clientHeight < 2,
  );
/** How far below the upper edge of the list something is. */
async function placeOf(page: Page, text: string) {
  const [box, frame] = [await bubble(page, text).boundingBox(), await log(page).boundingBox()];
  return (box?.y ?? NaN) - (frame?.y ?? NaN);
}
const countOf = async (page: Page) => Number.parseInt((await jump(page).textContent()) ?? '', 10);
/**
 * The number of messages after the last one on screen, once the list is at rest and its button says the same. The button
 * follows a frame or more later, because rows are measured first. Only the first `last` messages are there.
 */
async function countAtRest(page: Page, last: number) {
  let count = NaN;
  await expect(async () => {
    const seen = await log(page).evaluate(async (list) => {
      const lowest = () => {
        const end = list.getBoundingClientRect().bottom;
        const rows = [...list.querySelectorAll('[data-index]')];
        const shown = rows.filter((row) => row.getBoundingClientRect().top < end);
        return Number(/Tin (\d+)/.exec(shown.at(-1)?.textContent ?? '')?.[1]);
      };
      let [top, still] = [list.scrollTop, 0];
      while (still < 5) {
        await new Promise(requestAnimationFrame);
        still = list.scrollTop === top ? still + 1 : 0;
        top = list.scrollTop;
      }
      return lowest();
    });
    count = await countOf(page);
    expect(count).toBe(last - seen);
  }).toPass({ timeout: 5_000 });
  return count;
}
const look = (page: Page, visibility: 'visible' | 'hidden') =>
  page.evaluate((state) => {
    Object.defineProperty(document, 'visibilityState', { value: state, configurable: true });
    document.dispatchEvent(new Event('visibilitychange'));
  }, visibility);

const words = 'vài từ để dòng này dài thêm ';
const textOf = (number: number) => `Tin ${String(number)} ${words.repeat(number % 7)}`.trim();

/** Anh has read the first message and looks at something else; Thu reads along in a browser of her own. */
interface Fixtures {
  browser: Browser;
  page: Page;
  request: APIRequestContext;
}
async function start({ browser, page, request }: Fixtures) {
  const met = await meet(request);
  const ofThu = await (await browser.newContext()).newPage();
  await met.openAs(ofThu, met.thu);
  await met.openAs(page, met.anh);
  await met.say('Đầu tiên');
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  const leave = () => page.getByRole('link', { name: 'Write to somebody' }).click();
  const sayMany = async (count: number, from = 1) => {
    for (let number = from; number < from + count; number++) await met.say(textOf(number));
  };
  return { ...met, ofThu, leave, sayMany };
}
/**
 * Where it comes to rest: messages that arrive in two parts move the list twice, and when a sync ends the list goes to the
 * line once more.
 */
const expectLineAtTop = async (page: Page) => {
  await expect(line(page)).toBeInViewport();
  await expect(async () => {
    await line(page).evaluate(async (element) => {
      let [top, still] = [NaN, 0];
      while (still < 20) {
        await new Promise(requestAnimationFrame);
        const now = element.getBoundingClientRect().top;
        still = now === top ? still + 1 : 0;
        top = now;
      }
    });
    const [box, frame] = [await line(page).boundingBox(), await log(page).boundingBox()];
    const below = (box?.y ?? NaN) - (frame?.y ?? NaN);
    expect(below).toBeGreaterThanOrEqual(0);
    expect(below).toBeLessThan(150);
  }).toPass({ timeout: 5_000 });
};
/** The number of the last message that can be seen. */
const lowestOf = (page: Page) =>
  log(page).evaluate((list) => {
    const { top, bottom } = list.getBoundingClientRect();
    const numbers = [...list.querySelectorAll('[data-index]')]
      .filter((element) => {
        const box = element.getBoundingClientRect();
        return box.bottom > top && box.top < bottom;
      })
      .map((element) => Number(/Tin (\d+)/.exec(element.textContent)?.[1] ?? 0));
    return Math.max(0, ...numbers);
  });
/** Scrolls down until this message has been in sight. */
async function scrollTo(page: Page, number: number) {
  await log(page).hover();
  await expect(async () => {
    if ((await lowestOf(page)) < number) {
      await page.mouse.wheel(0, 600);
      // Once it has moved, or the next step would come on top of this one.
      await page.evaluate(async () => {
        for (let frame = 0; frame < 3; frame++) await new Promise(requestAnimationFrame);
      });
    }
    expect(await lowestOf(page)).toBeGreaterThanOrEqual(number);
  }).toPass({ intervals: [50], timeout: 40_000 });
}

test('200 new messages: at their line, and read as far as somebody scrolls', async ({
  browser,
  page,
  request,
}) => {
  const { ofThu, leave, sayMany } = await start({ browser, page, request });
  await leave();
  await sayMany(200);
  await expect(row(page)).toContainText('99+ unread messages', LIVE);
  await row(page).click();
  await expect(line(page)).toHaveText('99+ new messages');
  await expectLineAtTop(page);
  await expect(bubble(page, textOf(1))).toBeInViewport();
  await expect(jump(page)).toHaveText('99+ new messages');
  const before = await placeOf(page, textOf(1));
  await page.waitForTimeout(REPORTED);
  expect(await placeOf(page, textOf(1))).toBe(before);
  await expect(log(ofThu).getByText('Delivered', { exact: true })).toBeVisible();
  await expect(row(page)).toContainText('99+ unread messages');

  await scrollTo(page, 110);
  const count = await countAtRest(page, 200);
  await expect(row(page)).toContainText(`${String(count)} unread messages`);
  await scrollTo(page, 135);
  const left = await countAtRest(page, 200);
  expect(left).toBeLessThan(count);
  // Up again: what was seen stays seen.
  await page.mouse.wheel(0, -3_000);
  await page.waitForTimeout(500);
  expect(await countOf(page)).toBe(left);
  await expect(log(ofThu).getByText('Delivered', { exact: true })).toBeVisible();

  // The next visit begins where this one has ended.
  await page.reload();
  await expect(line(page)).toHaveText(`${String(left)} new messages`);
  await expectLineAtTop(page);
  await expect(bubble(page, textOf(201 - left))).toBeInViewport();

  await jump(page).click();
  await expect(bubble(page, textOf(200))).toBeInViewport();
  await expect(jump(page)).toBeHidden();
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  await expect(row(page)).not.toContainText('unread');
});

test('a few new messages: at the end, and all of them are read', async ({
  browser,
  page,
  request,
}) => {
  const { ofThu, leave, sayMany } = await start({ browser, page, request });
  await sayMany(30);
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  await leave();
  await sayMany(3, 31);
  await expect(row(page)).toContainText('3 unread messages', LIVE);
  await row(page).click();
  await expect(line(page)).toHaveText('3 new messages');
  await expect(bubble(page, textOf(33))).toBeInViewport();
  await expect.poll(() => isAtEnd(page)).toBe(true);
  await expect(jump(page)).toBeHidden();
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  await expect(row(page)).not.toContainText('unread');
});

test('what another device has read meanwhile is not new here', async ({
  browser,
  page,
  request,
}) => {
  const { id, anh, openAs, leave, sayMany } = await start({ browser, page, request });
  const phone = await (await browser.newContext()).newPage();
  await leave();
  await sayMany(40);
  await expect(row(page)).toContainText('40 unread messages', LIVE);
  await page.goto('about:blank');
  await openAs(phone, anh);
  await jump(phone).click();
  await expect(row(phone)).not.toContainText('unread', LIVE);
  await phone.waitForTimeout(REPORTED);
  // The store of this browser still says that there are 40.
  await openConversation(page, id);
  await expect(bubble(page, textOf(40))).toBeInViewport();
  await expect.poll(() => isAtEnd(page)).toBe(true);
  await expect(line(page)).toHaveCount(0);
  await expect(row(page)).not.toContainText('unread');
});

test('on a phone', async ({ browser, page, request }) => {
  const { ofThu, sayMany } = await start({ browser, page, request });
  await page.setViewportSize({ width: 390, height: 780 });
  await page.getByRole('link', { name: 'Back to the list' }).click();
  await sayMany(40);
  await expect(row(page)).toContainText('40 unread messages', LIVE);
  await row(page).click();
  await expect(line(page)).toHaveText('40 new messages');
  await expectLineAtTop(page);
  expect(await countOf(page)).toBeGreaterThan(20);
  await page.waitForTimeout(REPORTED);
  await expect(log(ofThu).getByText('Delivered', { exact: true })).toBeVisible();
  await jump(page).click();
  await expect(bubble(page, textOf(40))).toBeInViewport();
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
});

test('messages that arrive do not move what somebody reads further up', async ({
  browser,
  page,
  request,
}) => {
  const { id, leave, sayMany } = await start({ browser, page, request });
  await leave();
  await sayMany(60);
  await expect(row(page)).toContainText('60 unread messages', LIVE);
  // What comes before the first sync is over belongs to the new ones of this visit.
  const synced = page.waitForResponse((answer) => answer.url().includes(`/${id}/messages?`));
  await row(page).click();
  await (await synced).finished();
  await expectLineAtTop(page);
  await expect(jump(page)).toBeVisible();
  const [before, count] = [await placeOf(page, textOf(2)), await countOf(page)];
  await sayMany(3, 61);
  await expect.poll(() => countOf(page), LIVE).toBe(count + 3);
  expect(await placeOf(page, textOf(2))).toBe(before);
  await expect(line(page)).toHaveText('60 new messages');

  await log(page).hover();
  await page.mouse.wheel(0, 700);
  await page.waitForTimeout(500);
  const reading = textOf(12);
  const there = await placeOf(page, reading);
  await sayMany(2, 64);
  await page.waitForTimeout(1_000);
  expect(await placeOf(page, reading)).toBe(there);
});

test('back on the page: at the line for somebody who had read everything, otherwise where they were', async ({
  browser,
  page,
  request,
}) => {
  const { ofThu, sayMany } = await start({ browser, page, request });
  await sayMany(30);
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  await look(page, 'hidden');
  await sayMany(40, 31);
  await expect(row(page)).toContainText('40 unread messages', LIVE);
  await look(page, 'visible');
  await expect(line(page)).toHaveText('40 new messages');
  await expectLineAtTop(page);
  await page.waitForTimeout(REPORTED);
  await expect(log(ofThu).getByText('Delivered', { exact: true })).toBeVisible();

  await log(page).hover();
  await page.mouse.wheel(0, 700);
  await page.waitForTimeout(500);
  const there = await placeOf(page, textOf(41));
  await look(page, 'hidden');
  await sayMany(5, 71);
  await look(page, 'visible');
  await page.waitForTimeout(REPORTED);
  expect(Math.abs((await placeOf(page, textOf(41))) - there)).toBeLessThanOrEqual(1);

  // Writing goes to the end, as always.
  await page.getByRole('textbox').fill('Xong');
  await page.getByRole('textbox').press('Enter');
  await expect(bubble(page, 'Xong')).toBeInViewport();
  await expect.poll(() => isAtEnd(page)).toBe(true);
});

test('opened without a network: at the line once the messages are here', async ({
  browser,
  page,
  request,
}) => {
  const { ofThu, leave, sayMany } = await start({ browser, page, request });
  await sayMany(30);
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  await leave();
  await page.context().setOffline(true);
  await sayMany(40, 31);
  await row(page).click();
  await expect(bubble(page, textOf(30))).toBeInViewport();
  await page.waitForTimeout(500);
  await page.context().setOffline(false);
  await expect(line(page)).toHaveText('40 new messages', { timeout: 40_000 });
  await expectLineAtTop(page);
  await page.waitForTimeout(REPORTED);
  await expect(log(ofThu).getByText('Delivered', { exact: true })).toBeVisible();
  expect(await countOf(page)).toBeGreaterThan(20);
});

test('opened in a background tab: at the line once somebody looks at it', async ({
  browser,
  page,
  request,
}) => {
  const { id, anh, ofThu, sayMany } = await start({ browser, page, request });
  await page.goto('/new');
  await sayMany(40);
  // Another browser, where nothing is stored yet.
  const other = await (await browser.newContext()).newPage();
  await signIn(other, anh);
  // The list is stored; a tab in the background does not ask for it.
  await expect(row(other)).toContainText('40 unread messages', LIVE);
  await other.addInitScript(() => {
    Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true });
  });
  await other.goto(`/c/${id}`);
  await expect(log(other)).toBeVisible();
  await other.waitForTimeout(REPORTED);
  await expect(log(ofThu).getByText('Delivered', { exact: true })).toBeVisible();
  await look(other, 'visible');
  await expect(line(other)).toHaveText('40 new messages');
  await expectLineAtTop(other);
  await other.waitForTimeout(REPORTED);
  await expect(log(ofThu).getByText('Delivered', { exact: true })).toBeVisible();
  expect(await countOf(other)).toBeGreaterThan(20);
});

test('while the messages cannot be read, one that arrives is still in sight at the end', async ({
  browser,
  page,
  request,
}) => {
  const { id, ofThu, leave, sayMany } = await start({ browser, page, request });
  await sayMany(30);
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  await leave();
  await page.route(new RegExp(`/${id}/messages\\?`), (route) =>
    route.fulfill({ status: 503, json: { code: 'unavailable' } }),
  );
  await row(page).click();
  await expect(bubble(page, textOf(30))).toBeInViewport();
  await expect(page.getByRole('status').filter({ hasText: /./ }).first()).toBeVisible();
  await sayMany(2, 31);
  await expect(bubble(page, textOf(32))).toBeInViewport();
  await expect(jump(page)).toBeHidden();
});

/** Remembers the last message that somebody could see, and rows that look like neighbours and are not. */
const watch = (page: Page) =>
  page.addInitScript(() => {
    const seen = new Map<number, number>();
    const found = { last: 0, gaps: [] as string[] };
    Object.assign(window, { found });
    const step = () => {
      const list = document.querySelector('[role=log]');
      const now = performance.now();
      const frame = list?.getBoundingClientRect();
      const rows = [...(list?.querySelectorAll<HTMLElement>('[data-index]') ?? [])]
        .map((row) => ({
          index: Number(row.dataset.index),
          number: Number(/Tin (\d+)/.exec(row.textContent)?.[1] ?? NaN),
          box: row.getBoundingClientRect(),
        }))
        .filter(({ number }) => !Number.isNaN(number));
      const here = new Set<number>();
      for (const { index, number, box } of rows) {
        const next = rows.find((row) => row.index === index + 1);
        if (next !== undefined && next.number !== number + 1)
          found.gaps.push(`${String(number)} ${String(next.number)}`);
        if (frame && box.bottom > frame.top && box.top < frame.bottom) here.add(number);
      }
      for (const number of seen.keys()) if (!here.has(number)) seen.delete(number);
      if (document.visibilityState === 'visible')
        for (const number of here) {
          if (!seen.has(number)) seen.set(number, now);
          // In two frames, or longer: the first one may be drawn on the way to another place.
          if (now > (seen.get(number) ?? now)) found.last = Math.max(found.last, number);
        }
      requestAnimationFrame(step);
    };
    requestAnimationFrame(step);
  });

/** What the server says. */
async function unreadOf(request: APIRequestContext, headers: Record<string, string>, id: string) {
  const inbox = (await (await request.get('/v1/sync/inbox', { headers })).json()) as {
    items: { id: string; me: { unread_count: number } }[];
  };
  return inbox.items.find((each) => each.id === id)?.me.unread_count ?? NaN;
}

test.describe('what counts as read was on screen', () => {
  /** Anh has read 20 messages and looks at something else. */
  async function startWatched(fixtures: Fixtures) {
    const { page, request } = fixtures;
    await watch(page);
    const met = await start(fixtures);
    const headers = await tokenOf(request, met.anh);
    const unread = () => unreadOf(request, headers, met.id);
    await met.sayMany(20);
    await expect.poll(unread, LIVE).toBe(0);
    await met.leave();
    /** Of `total` messages. Returns how many are left. */
    const expectHonest = async (total: number) => {
      await page.waitForTimeout(REPORTED);
      const left = await unread();
      const last = await page.evaluate(
        () => (window as unknown as { found: { last: number } }).found.last,
      );
      expect(total - left).toBeLessThanOrEqual(last);
      return left;
    };
    return { ...met, expectHonest };
  }

  test('when messages arrive during the first sync', async ({ browser, page, request }) => {
    const { sayMany, expectHonest } = await startWatched({ browser, page, request });
    let release: () => void = () => undefined;
    const held = new Promise<void>((resolve) => (release = resolve));
    await page.route(/\/messages\?|sync\/inbox/, async (route) => {
      await held;
      await route.continue().catch(() => undefined);
    });
    const sending = sayMany(40, 21);
    await row(page).click();
    await sending;
    await expect(row(page)).toContainText(/\d unread messages/, LIVE);
    release();
    await expect(line(page)).toBeVisible(LIVE);
    await expectHonest(60);
  });

  test('when messages arrive in the first moments', async ({ browser, page, request }) => {
    const { sayMany, expectHonest } = await startWatched({ browser, page, request });
    await sayMany(30, 21);
    const sending = sayMany(30, 51);
    await row(page).click();
    await sending;
    expect(await expectHonest(80)).toBeGreaterThan(20);
    await expect(line(page)).toBeInViewport();
  });
});

test.describe('the messages at the line are not stored (STORY-0508)', () => {
  /** Anh has read the first message on this device; everything else happens on another one. */
  async function startElsewhere(fixtures: Fixtures, count: number) {
    const { browser, page } = fixtures;
    const met = await start(fixtures);
    await met.leave();
    await met.sayMany(count);
    await expect(row(page)).toContainText('unread messages', LIVE);
    await page.goto('about:blank');
    const other = await (await browser.newContext()).newPage();
    await watch(other);
    const gaps = () =>
      other.evaluate(() => (window as unknown as { found: { gaps: string[] } }).found.gaps);
    const expectNothingRead = async () => {
      await other.waitForTimeout(REPORTED);
      // Her page has all of them, so its state is the one of the last.
      await expect(bubble(met.ofThu, textOf(count))).toBeInViewport(LIVE);
      await expect(met.ofThu.getByText('Delivered', { exact: true })).toBeVisible();
      await expect(met.ofThu.getByText(/^Seen by/)).toHaveCount(0);
    };
    return { ...met, other, gaps, expectNothingRead };
  }
  /** Waits until nothing moves any more, then says where `text` is. */
  async function restingPlaceOf(page: Page, text: string) {
    let before = NaN;
    await expect(async () => {
      const now = await placeOf(page, text);
      const isResting = now === before;
      before = now;
      expect(isResting).toBe(true);
    }).toPass({ intervals: [100] });
    return before;
  }
  test('first opening: at the line, down until nothing is missing, then to the end', async ({
    browser,
    page,
    request,
  }) => {
    const { anh, ofThu, openAs, other, gaps, expectNothingRead } = await startElsewhere(
      { browser, page, request },
      200,
    );
    await openAs(other, anh);
    await expect(line(other)).toHaveText('99+ new messages');
    await expectLineAtTop(other);
    await expect(jump(other)).toHaveText('99+ new messages');
    const before = await restingPlaceOf(other, textOf(1));
    await expectNothingRead();
    expect(await placeOf(other, textOf(1))).toBe(before);
    await expect(row(other)).toContainText('99+ unread messages');

    await scrollTo(other, 140);
    const count = await countAtRest(other, 200);
    await expect(row(other)).toContainText(`${String(count)} unread messages`);
    await scrollTo(other, 200);
    await expect.poll(() => isAtEnd(other)).toBe(true);
    await expect(jump(other)).toBeHidden();
    await expect(ofThu.getByText(/^Seen by/)).toBeVisible(LIVE);
    expect(await gaps()).toEqual([]);
  });

  test('nothing jumps when a page arrives, when both parts join, and when a message arrives', async ({
    browser,
    page,
    request,
  }) => {
    const { anh, openAs, other, gaps, sayMany } = await startElsewhere(
      { browser, page, request },
      160,
    );
    let release: () => void = () => undefined;
    const held = new Promise<void>((resolve) => (release = resolve));
    let isAsked = false;
    await other.route(/after_seq=100&/, async (route) => {
      isAsked = true;
      await held;
      await route.continue();
    });
    await openAs(other, anh);
    await expect(line(other)).toBeInViewport();
    // Tin 99 is the last one before the gap: the first message has no number.
    await scrollTo(other, 99);
    await expect.poll(() => isAsked).toBe(true);
    await expect(log(other).getByText('Loading the next messages…')).toBeVisible();
    await other.mouse.wheel(0, 3_000);
    const before = await restingPlaceOf(other, textOf(99));
    const count = await countOf(other);
    expect(count).toBe(61);
    await sayMany(2, 161);
    await expect.poll(() => countOf(other), LIVE).toBe(63);
    expect(await placeOf(other, textOf(99))).toBe(before);
    release();
    await expect(log(other).getByText('Loading the next messages…')).toHaveCount(0);
    await expect(bubble(other, textOf(100))).toBeAttached();
    await other.waitForTimeout(500);
    expect(Math.abs((await placeOf(other, textOf(99))) - before)).toBeLessThanOrEqual(1);
    await scrollTo(other, 162);
    await expect(jump(other)).toBeHidden();
    expect(await gaps()).toEqual([]);
  });

  test('the button leads to the end and counts everything; upwards nothing is left out', async ({
    browser,
    page,
    request,
  }) => {
    const { anh, ofThu, openAs, other, gaps, say } = await startElsewhere(
      { browser, page, request },
      200,
    );
    await openAs(other, anh);
    await expect(line(other)).toBeInViewport();
    await jump(other).click();
    await expect(bubble(other, textOf(200))).toBeInViewport();
    await expect.poll(() => isAtEnd(other)).toBe(true);
    await expect(jump(other)).toBeHidden();
    await expect(row(other)).not.toContainText('unread');
    await expect(ofThu.getByText(/^Seen by/)).toBeVisible(LIVE);
    await say('Tin 201');
    await expect(bubble(other, 'Tin 201')).toBeInViewport();
    await log(other).hover();
    await expect(async () => {
      await other.mouse.wheel(0, -2_000);
      await expect(line(other)).toBeInViewport({ timeout: 50 });
    }).toPass({ intervals: [50], timeout: 30_000 });
    expect(await gaps()).toEqual([]);
  });

  test('writing leads to the end as well', async ({ browser, page, request }) => {
    const { anh, openAs, other } = await startElsewhere({ browser, page, request }, 160);
    await openAs(other, anh);
    await expect(line(other)).toBeInViewport();
    await other.getByRole('textbox').fill('Xong');
    await other.getByRole('textbox').press('Enter');
    await expect(bubble(other, 'Xong')).toBeInViewport();
    await expect(bubble(other, textOf(160))).toBeInViewport();
    await expect.poll(() => isAtEnd(other)).toBe(true);
    await expect(jump(other)).toBeHidden();
  });

  test('writing before the messages are here leads to the end, not to the line', async ({
    browser,
    page,
    request,
  }) => {
    const { id, anh, other } = await startElsewhere({ browser, page, request }, 160);
    let release: () => void = () => undefined;
    const held = new Promise<void>((resolve) => (release = resolve));
    await other.route(/\/messages\?/, async (route) => {
      await held;
      await route.continue();
    });
    await signIn(other, anh);
    await other.goto(`/c/${id}`);
    for (const text of ['Một', 'Hai']) {
      await other.getByRole('textbox').fill(text);
      await other.getByRole('textbox').press('Enter');
    }
    await expect(row(other)).toContainText('You: Hai', LIVE);
    release();
    await expect(bubble(other, textOf(160))).toBeInViewport();
    await other.waitForTimeout(500);
    await expect(bubble(other, 'Hai')).toBeInViewport();
    await expect.poll(() => isAtEnd(other)).toBe(true);
  });

  test('a load that fails says so, reads nothing, and can be tried again', async ({
    browser,
    page,
    request,
  }) => {
    const { anh, openAs, other, expectNothingRead } = await startElsewhere(
      { browser, page, request },
      200,
    );
    const refuse = (route: Route) => route.fulfill({ status: 503, json: { code: 'unavailable' } });
    await other.route(/around_seq=/, refuse);
    await openAs(other, anh);
    await expect(other.getByRole('alert')).toHaveText(
      'The messages where you stopped reading could not be loaded.',
    );
    await expect(log(other)).toHaveCount(0);
    await expectNothingRead();
    await expect(row(other)).toContainText('99+ unread messages');
    await other.unroute(/around_seq=/);
    await other.route(/after_seq=/, refuse);
    await other.getByRole('button', { name: 'Try again' }).click();
    await expect(line(other)).toHaveText('99+ new messages');
    await expectLineAtTop(other);

    await scrollTo(other, 99);
    await expect(log(other).getByText('The next messages could not be loaded.')).toBeVisible();
    await other.unroute(/after_seq=/);
    await log(other).getByRole('button', { name: 'Try again' }).click();
    await scrollTo(other, 120);
  });

  test('a reload in the middle goes on there', async ({ browser, page, request }) => {
    const { anh, openAs, other, gaps } = await startElsewhere({ browser, page, request }, 300);
    await openAs(other, anh);
    await expect(line(other)).toBeInViewport();
    await scrollTo(other, 60);
    await expect(row(other)).toContainText('99+ unread messages');
    await other.waitForTimeout(REPORTED);
    const last = await lowestOf(other);
    await other.reload();
    await expect(line(other)).toHaveText('99+ new messages');
    await expectLineAtTop(other);
    await expect(bubble(other, textOf(last + 1))).toBeInViewport();
    await scrollTo(other, 230);
    await countAtRest(other, 300);
    expect(await gaps()).toEqual([]);
  });

  test('back on the page: the place is kept, also when everything was read elsewhere', async ({
    browser,
    page,
    request,
  }) => {
    const { id, anh, openAs, other, sayMany } = await startElsewhere(
      { browser, page, request },
      200,
    );
    await openAs(other, anh);
    await expect(line(other)).toBeInViewport();
    await scrollTo(other, 40);
    const text = textOf(await lowestOf(other));
    const before = await restingPlaceOf(other, text);
    await look(other, 'hidden');
    await sayMany(3, 201);
    const headers = await tokenOf(request, anh);
    await request.post(`/v1/conversations/${id}/read`, { headers, data: { read_seq: 204 } });
    await look(other, 'visible');
    await expect(row(other)).not.toContainText('unread', LIVE);
    await other.waitForTimeout(REPORTED);
    expect(Math.abs((await placeOf(other, text)) - before)).toBeLessThanOrEqual(1);
    await expect(jump(other)).toHaveText('99+ new messages');
  });

  test('a second tab that begins elsewhere does not make the first one count anything', async ({
    browser,
    page,
    request,
  }) => {
    const { id, anh, openAs, other, gaps } = await startElsewhere({ browser, page, request }, 400);
    await openAs(other, anh);
    await expect(line(other)).toBeInViewport();
    await other.waitForTimeout(REPORTED);
    const headers = await tokenOf(request, anh);
    // Somebody reads up to Tin 249 with another device.
    await request.post(`/v1/conversations/${id}/read`, { headers, data: { read_seq: 250 } });
    await expect.poll(() => unreadOf(request, headers, id), LIVE).toBe(151);
    const second = await other.context().newPage();
    await openConversation(second, id);
    await expect(bubble(second, textOf(250))).toBeInViewport(LIVE);
    await expectLineAtTop(second);
    // The first one begins anew after what was on screen in the second one.
    await expect(async () => {
      expect(await lowestOf(other)).toBeGreaterThan(250);
      await expectLineAtTop(other);
    }).toPass(LIVE);
    await other.waitForTimeout(REPORTED);
    expect(await unreadOf(request, headers, id)).toBeGreaterThan(130);
    expect(await gaps()).toEqual([]);
  });

  test('on a phone', async ({ browser, page, request }) => {
    const { anh, ofThu, openAs, other, gaps, expectNothingRead } = await startElsewhere(
      { browser, page, request },
      200,
    );
    await other.setViewportSize({ width: 390, height: 780 });
    await openAs(other, anh);
    await expect(line(other)).toHaveText('99+ new messages');
    await expectLineAtTop(other);
    await expectNothingRead();
    await scrollTo(other, 130);
    await jump(other).click();
    await expect(bubble(other, textOf(200))).toBeInViewport();
    await expect(ofThu.getByText(/^Seen by/)).toBeVisible(LIVE);
    expect(await gaps()).toEqual([]);
  });

  test('more than 1,000 missed messages: at the line, and nothing is read before it is seen', async ({
    browser,
    page,
    request,
  }) => {
    test.setTimeout(120_000);
    let isAway = false;
    const sockets: WebSocketRoute[] = [];
    await page.routeWebSocket(/\/rt\/v1/, (socket) => {
      if (isAway) void socket.close();
      else {
        socket.connectToServer();
        sockets.push(socket);
      }
    });
    const { id, anh, ofThu, say, sayMany } = await start({ browser, page, request });
    const headers = await tokenOf(request, anh);
    const unread = () => unreadOf(request, headers, id);
    // More than the page around the line has of them, so the oldest ones on screen go.
    await sayMany(80);
    await expect.poll(unread, LIVE).toBe(0);
    await ofThu.close();
    isAway = true;
    await page.context().setOffline(true);
    for (const socket of sockets) await socket.close();
    await sayMany(80, 81);
    // Nobody looks at these, so their order does not matter.
    for (let sent = 0; sent < 920; sent += 10)
      await Promise.all(Array.from({ length: 10 }, () => say('…')));
    await sayMany(20, 1_081);
    isAway = false;
    await page.context().setOffline(false);
    await expect(line(page)).toHaveText('99+ new messages', { timeout: 40_000 });
    await expectLineAtTop(page);
    await expect(bubble(page, textOf(81))).toBeInViewport();
    await page.waitForTimeout(REPORTED);
    expect(await unread()).toBeGreaterThan(1_000);
    await expect(row(page)).toContainText('99+ unread messages');
    await scrollTo(page, 125);
    await expect(jump(page)).toHaveText('99+ new messages');
    await jump(page).click();
    await expect(bubble(page, textOf(1_100))).toBeInViewport();
    await expect.poll(unread, LIVE).toBe(0);
    await expect(row(page)).not.toContainText('unread');
  });
});
