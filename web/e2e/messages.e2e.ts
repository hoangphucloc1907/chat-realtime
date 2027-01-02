import { expect, type Page } from '@playwright/test';
import { meet, register, signIn, tokenOf } from './account';
import { test } from './test';

const log = (page: Page) => page.getByRole('log', { name: 'Messages' });
const composer = (page: Page) => page.getByRole('textbox');
const bubble = (page: Page, text: string) => log(page).getByText(text, { exact: true });

/** Where something is on the screen, once it no longer moves. */
async function placeOf(page: Page, text: string) {
  let last = NaN;
  await expect(async () => {
    const box = await bubble(page, text).boundingBox();
    const before = last;
    last = box?.y ?? NaN;
    expect(last).toBe(before);
  }).toPass();
  return last;
}
const isAtEnd = (page: Page) =>
  log(page).evaluate(
    (element) => element.scrollHeight - element.scrollTop - element.clientHeight < 2,
  );
/** The next poll at once instead of within 15 s. */
const poll = (page: Page) => page.evaluate(() => dispatchEvent(new Event('focus')));

test('UJ-02 as far as REST allows: write, receive, answer', async ({ browser, page, request }) => {
  const violations: string[] = [];
  page.on('console', (message) => {
    if (/Content Security Policy/i.test(message.text())) violations.push(message.text());
  });
  const { anh, thu, openAs } = await meet(request);
  const otherPage = await (await browser.newContext()).newPage();
  await openAs(page, anh);
  await openAs(otherPage, thu);
  await expect(page.getByText(/No messages yet/)).toBeVisible();

  await composer(page).fill('Tới nơi chưa?');
  await composer(page).press('Enter');
  await expect(bubble(page, 'Tới nơi chưa?')).toBeVisible();
  await expect(log(page).getByText(/^(Sent|Delivered|Seen by .*)$/)).toBeVisible();
  await expect(composer(page)).toBeFocused();
  await expect(bubble(otherPage, 'Tới nơi chưa?')).toBeVisible({ timeout: 20_000 });

  await composer(otherPage).fill('Rồi <b>nè</b>');
  await otherPage.getByRole('button', { name: 'Send' }).click();
  await expect(bubble(page, 'Rồi <b>nè</b>')).toBeVisible({ timeout: 20_000 });
  await expect(page.getByRole('navigation').getByText('Rồi <b>nè</b>')).toBeVisible();
  expect(violations).toEqual([]);
});

test('older messages load without moving what is being read; new ones wait below', async ({
  page,
  request,
}) => {
  const { id, anh, say, openAs } = await meet(request);
  const words = 'vài từ để dòng này dài thêm ';
  for (let number = 1; number <= 130; number++) {
    await say(`Tin ${String(number)} ${words.repeat(number % 7)}`.trim());
  }
  // All but one were read with another device, or it would open at the first one (STORY-0508).
  const headers = await tokenOf(request, anh);
  await request.post(`/v1/conversations/${id}/read`, { headers, data: { read_seq: 129 } });
  const textOf = (number: number) => `Tin ${String(number)} ${words.repeat(number % 7)}`.trim();
  // The answer waits until the place has been measured.
  let release: () => void = () => undefined;
  const gate = new Promise<void>((resolve) => (release = resolve));
  await page.route(/before_seq=81$/, async (route) => {
    await gate;
    await route.continue();
  });
  await openAs(page, anh);
  await expect(bubble(page, textOf(130))).toBeInViewport();
  expect(await isAtEnd(page)).toBe(true);
  expect(await log(page).locator('[data-index]').count()).toBeLessThan(45);
  // Seen at the end, so only what comes later is new.
  await expect(page.getByRole('navigation').getByRole('link').first()).not.toContainText('unread');

  // At the very top, where only the older messages can push what is there.
  await log(page).evaluate((element) => {
    element.scrollTop = 0;
  });
  await expect(page.getByText('Loading older messages…')).toBeVisible();
  const before = await placeOf(page, textOf(82));
  release();
  await expect(page.getByText('Loading older messages…')).toBeHidden();
  await expect(bubble(page, textOf(80))).toBeAttached();
  expect(
    Math.abs((await placeOf(page, textOf(82))) - before),
    `before ${String(before)}`,
  ).toBeLessThanOrEqual(1);

  // All the way up, then everything is there in the right order.
  await expect(async () => {
    await log(page).evaluate((element) => {
      element.scrollTop = 0;
    });
    await expect(bubble(page, 'Tin 1 vài từ để dòng này dài thêm')).toBeInViewport({
      timeout: 500,
    });
  }).toPass();

  const reading = await placeOf(page, textOf(3));
  await say('Tin mới');
  await poll(page);
  const newer = page.getByRole('button', { name: '1 new message' });
  await expect(newer).toBeVisible();
  expect(await placeOf(page, textOf(3))).toBe(reading);
  await newer.click();
  await expect(bubble(page, 'Tin mới')).toBeInViewport();
  await expect(newer).toBeHidden();
  expect(await isAtEnd(page)).toBe(true);

  // At the end, the next one scrolls the list; so does a composer that grows.
  await say('Tin mới nữa');
  await poll(page);
  await expect(bubble(page, 'Tin mới nữa')).toBeInViewport();
  await composer(page).fill('một\nhai\nba\nbốn\nnăm\nsáu\nbảy\ntám\nchín');
  await expect(bubble(page, 'Tin mới nữa')).toBeInViewport({ ratio: 1 });
  expect((await composer(page).boundingBox())?.height).toBeLessThanOrEqual(168);
});

test('an answer that is lost does not make two messages', async ({ page, request }) => {
  const { anh, say, openAs } = await meet(request);
  await say('Chào');
  await openAs(page, anh);
  await expect(bubble(page, 'Chào')).toBeVisible();
  await page.route(
    /\/messages$/,
    async (route) => {
      await route.fetch(); // The server stores it.
      await route.abort();
    },
    { times: 1 },
  );
  await composer(page).fill('Một lần thôi');
  await composer(page).press('Enter');
  // It is sent again by itself.
  await expect(log(page).getByText('Sent', { exact: true })).toBeVisible();
  await page.reload();
  await expect(bubble(page, 'Một lần thôi')).toHaveCount(1);
});

for (const first of ['the messages', 'the confirmation']) {
  test(`a message that was stored above the loaded page: the list is at its end, ${first} first`, async ({
    page,
    request,
  }) => {
    const { id, anh, say, openAs } = await meet(request);
    await say('Hi');
    // Without events, so that only the two answers decide what happens when.
    await page.routeWebSocket(/\/rt\/v1/, (socket) => socket.close());
    let works = false;
    let release: () => void = () => undefined;
    const gate = new Promise<void>((resolve) => (release = resolve));
    await page.route(new RegExp(`/${id}/messages`), async (route) => {
      const isSending = route.request().method() === 'POST';
      if (!works && isSending) await route.fetch(); // Stored, but the answer is lost.
      if (!works) return route.abort();
      if (isSending !== (first === 'the confirmation')) await gate;
      return route.continue();
    });
    await openAs(page, anh);
    await composer(page).fill('Stored long ago');
    await composer(page).press('Enter');
    await expect(page.getByText('Waiting for the network')).toBeVisible();
    for (let number = 1; number <= 60; number++) await say(`Tin ${String(number)}`);
    works = true;
    // Coming back asks for the messages and sends what waits, both at once.
    await page.evaluate(() => {
      dispatchEvent(new Event('online'));
    });
    if (first === 'the messages') await expect(bubble(page, 'Tin 60')).toBeAttached();
    // Only the confirmation takes it off the screen while the messages are held back.
    else await expect(bubble(page, 'Stored long ago')).toHaveCount(0);
    release();
    await expect(bubble(page, 'Tin 60')).toBeInViewport();
    await expect(page.getByText('Waiting for the network')).toBeHidden();
    await expect(bubble(page, 'Stored long ago')).toHaveCount(0);
    await expect.poll(() => isAtEnd(page)).toBe(true);
  });
}

test('Enter that ends a composition does not send, the next one does', async ({
  page,
  request,
}) => {
  const { anh, say, openAs } = await meet(request);
  await say('Chào');
  await openAs(page, anh);
  await expect(bubble(page, 'Chào')).toBeVisible();
  const keyboard = await page.context().newCDPSession(page);
  await composer(page).focus();
  // What a Vietnamese input method does while "tới" is being typed.
  for (const text of ['t', 'to', 'tơ', 'tới']) {
    await keyboard.send('Input.imeSetComposition', {
      text,
      selectionStart: text.length,
      selectionEnd: text.length,
    });
  }
  const enter = { key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 229 };
  await keyboard.send('Input.dispatchKeyEvent', { type: 'rawKeyDown', ...enter });
  await keyboard.send('Input.insertText', { text: 'tới' });
  await keyboard.send('Input.dispatchKeyEvent', { type: 'keyUp', ...enter });
  await expect(composer(page)).toHaveValue('tới');
  await expect(log(page).locator('[data-index]')).toHaveCount(1);

  await composer(page).press('Enter');
  await expect(bubble(page, 'tới')).toHaveCount(1);
  await expect(composer(page)).toHaveValue('');
});

test('a confirmed message does not take somebody who reads further up to the end', async ({
  page,
  request,
}) => {
  const { anh, say, openAs } = await meet(request);
  for (let number = 1; number <= 40; number++) await say(`Tin ${String(number)}`);
  await openAs(page, anh);
  // More than fit on the screen, so it opens where they begin.
  await expect(bubble(page, 'Tin 1')).toBeInViewport();
  await page.getByRole('button', { name: /new messages$/ }).click();
  await expect(bubble(page, 'Tin 40')).toBeInViewport();
  let release: () => void = () => undefined;
  const gate = new Promise<void>((resolve) => (release = resolve));
  let count = 0;
  await page.route(/\/messages$/, async (route) => {
    count++;
    if (count === 1) {
      await route.fulfill({ status: 404, json: { code: 'not_found' } });
      return;
    }
    await gate;
    await route.continue();
  });
  for (const text of ['Hỏng', 'Đang gửi']) {
    await composer(page).fill(text);
    await composer(page).press('Enter');
  }
  await expect(page.getByRole('button', { name: 'Try again' })).toBeVisible();
  await log(page).evaluate((element) => {
    element.scrollTop = 0;
  });
  const before = await placeOf(page, 'Tin 1');
  release();
  await expect(page.getByRole('navigation').getByText('Đang gửi')).toBeVisible();
  expect(await placeOf(page, 'Tin 1')).toBe(before);
});

test('on a phone the list is where it was after a conversation was open', async ({
  page,
  request,
}) => {
  const id = (index: number) => `0193b0e4-7c1a-7d32-9f0e-${String(index).padStart(12, '0')}`;
  await page.route('**/v1/sync/inbox*', (route) =>
    route.fulfill({
      json: {
        items: Array.from({ length: 100 }, (_, index) => ({
          id: id(index),
          kind: 'group',
          title: `Group ${String(index)}`,
          head: { last_seq: 1, last_mod_seq: 0, membership_version: 1 },
          me: { joined_at_seq: 0 },
          last_activity_at: new Date(Date.now() - index * 60_000).toISOString(),
        })),
      },
    }),
  );
  await page.route('**/v1/conversations/**', (route) =>
    route.fulfill({ json: { items: [], has_more_before: false, has_more_after: false } }),
  );
  await page.setViewportSize({ width: 390, height: 700 });
  await signIn(page, await register(request));
  const list = page.getByRole('navigation', { name: 'Conversations' });
  const row = list.getByRole('link', { name: 'Group 54' });
  await expect(async () => {
    await list.evaluate((element) => {
      element.scrollTop = 50 * 67;
    });
    await expect(row).toBeInViewport({ timeout: 500 });
  }).toPass();
  await page.waitForTimeout(300);
  const before = (await row.boundingBox())?.y;
  await row.click();
  await expect(composer(page)).toBeVisible();
  await page.waitForTimeout(300);
  await page.getByRole('link', { name: 'Back to the list' }).click();
  await expect(row).toBeInViewport();
  await expect.poll(async () => (await row.boundingBox())?.y).toBe(before);
});

test('a link opens without access to this page and without a referrer, and a long one wraps', async ({
  page,
  request,
}) => {
  const { anh, say, openAs } = await meet(request);
  const long = `https://example.test/${'x'.repeat(900)}`;
  await say(`Dài: ${long}`);
  // Everything after the first character is meant to run from right to left.
  await say('\u202Exem https://example.test/abc?d=1 nhé');
  await say('javascript:alert(1) <img src=x onerror=alert(1)>');
  await page.setViewportSize({ width: 320, height: 700 });
  await openAs(page, anh);
  const link = log(page).getByRole('link', { name: 'https://example.test/abc?d=1' });
  await expect(link).toBeVisible();
  await expect(log(page).getByRole('link')).toHaveCount(2);
  const overflow = await log(page).evaluate((element) => element.scrollWidth - element.clientWidth);
  expect(overflow).toBe(0);

  // The letters of the address are where they belong: "h" is on the left of "1".
  const [first, last] = await link.evaluate((element) => {
    const at = (index: number) => {
      const range = document.createRange();
      const text = element.firstChild as Text;
      range.setStart(text, index);
      range.setEnd(text, index + 1);
      return range.getBoundingClientRect().left;
    };
    return [at(0), at('https://example.test/abc?d='.length)];
  });
  expect(first).toBeLessThan(last);

  await page.context().route('https://example.test/**', async (route) => {
    const referrer = await route.request().headerValue('referer');
    await route.fulfill({ contentType: 'text/html', body: `<p>${referrer ?? 'no referrer'}</p>` });
  });
  const [opened] = await Promise.all([page.waitForEvent('popup'), link.click()]);
  await expect(opened.getByText('no referrer')).toBeVisible();
  expect(await opened.evaluate(() => window.opener === null && document.referrer === '')).toBe(
    true,
  );
  await expect(composer(page)).toBeVisible(); // This page has stayed.
});
