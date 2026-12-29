import { expect, test, type APIRequestContext, type Browser, type Page } from '@playwright/test';
import { meet, signIn } from './account';

// STORY-0507: what counts as read is what somebody has seen (FR-071), so a conversation opens where they stopped reading.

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
const expectLineAtTop = async (page: Page) => {
  await expect(line(page)).toBeInViewport();
  const [box, frame] = [await line(page).boundingBox(), await log(page).boundingBox()];
  const below = (box?.y ?? NaN) - (frame?.y ?? NaN);
  expect(below).toBeGreaterThanOrEqual(0);
  expect(below).toBeLessThan(150);
};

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

  await log(page).hover();
  await expect(async () => {
    await page.mouse.wheel(0, 1_500);
    await expect(row(page)).toContainText(/\d unread messages/, { timeout: 200 });
  }).toPass({ intervals: [50] });
  await page.waitForTimeout(500);
  const count = await countOf(page);
  await expect(row(page)).toContainText(`${String(count)} unread messages`);
  await page.mouse.wheel(0, 1_500);
  await expect.poll(() => countOf(page)).toBeLessThan(count);
  const left = await countOf(page);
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
  await page.goto(`/c/${id}`);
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
  const { leave, sayMany } = await start({ browser, page, request });
  await leave();
  await sayMany(60);
  await expect(row(page)).toContainText('60 unread messages', LIVE);
  await row(page).click();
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
