import { expect, type Page } from '@playwright/test';
import { meet, openConversation } from './account';
import { test } from './test';

// STORY-0502: two people, one of them with two devices, in front of the real servers (FR-060, FR-071, F06, F07).

const log = (page: Page) => page.getByRole('log', { name: 'Messages' });
const row = (page: Page) => page.getByRole('navigation').getByRole('link').first();
const bubble = (page: Page, text: string) => log(page).getByText(text, { exact: true });
const write = async (page: Page, text: string) => {
  await page.getByRole('textbox').fill(text);
  await page.getByRole('textbox').press('Enter');
};
/** QS-019 is 2 s; the rest is for the machine that runs the tests. Shorter than the 15 s after which a page asks. */
const LIVE = { timeout: 8_000 };

/** The browser itself cannot hide a page here, so the page is told what it would see. */
const look = (page: Page, visibility: 'visible' | 'hidden') =>
  page.evaluate((state) => {
    Object.defineProperty(document, 'visibilityState', { value: state, configurable: true });
    document.dispatchEvent(new Event('visibilitychange'));
  }, visibility);

test('sent, delivered, seen; and reading on one device clears the count on the other', async ({
  browser,
  page: laptop,
  request,
}) => {
  const { id, anh, thu, say, openAs } = await meet(request);
  const phone = await (await browser.newContext()).newPage();
  const ofThu = await (await browser.newContext()).newPage();
  await openAs(laptop, anh);
  await write(laptop, 'Tới nơi chưa?');
  await expect(log(laptop).getByText('Sent', { exact: true })).toBeVisible();

  // Thu is there, but looks at something else.
  await openAs(ofThu, thu);
  await expect(log(laptop).getByText(`Seen by ${thu.name}`)).toBeVisible(LIVE);
  await ofThu.goto('/');
  await write(laptop, 'Còn đó không?');
  await expect(log(laptop).getByText('Delivered', { exact: true })).toBeVisible(LIVE);
  await expect(row(ofThu)).toContainText('1 unread message');
  await row(ofThu).click();
  await expect(log(laptop).getByText(`Seen by ${thu.name}`)).toBeVisible(LIVE);
  await expect(log(laptop).getByText('Delivered', { exact: true })).toHaveCount(0);
  await expect(row(ofThu)).not.toContainText('unread');
  await laptop.reload();
  await expect(log(laptop).getByText(`Seen by ${thu.name}`)).toBeVisible(LIVE);

  // The second device of Anh.
  await laptop.goto('/new');
  await openAs(phone, anh);
  await phone.goto('/new');
  await say('Một');
  await say('Hai');
  await expect(row(laptop)).toContainText('2 unread messages', LIVE);
  await expect(row(phone)).toContainText('2 unread messages', LIVE);
  await openConversation(phone, id);
  await expect(log(phone).getByText('2 new messages')).toBeVisible();
  await expect(row(laptop)).not.toContainText('unread', LIVE);
  await laptop.reload();
  await expect(row(laptop)).toBeVisible();
  await expect(row(laptop)).not.toContainText('unread');
});

test('nothing is read in a page that nobody can see', async ({ browser, page, request }) => {
  const { anh, thu, say, openAs } = await meet(request);
  const ofThu = await (await browser.newContext()).newPage();
  await openAs(ofThu, thu);
  await openAs(page, anh);
  await say('Một');
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  await look(page, 'hidden');
  await say('Hai');
  await expect(bubble(page, 'Hai')).toBeVisible(LIVE);
  await expect(log(ofThu).getByText('Delivered', { exact: true })).toBeVisible(LIVE);
  await expect(row(page)).toContainText('1 unread message');
  await look(page, 'visible');
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  await expect(log(page).getByText('1 new message')).toBeVisible();
  await expect(row(page)).not.toContainText('unread');
});

test('what is read during an interruption reaches the server afterwards', async ({
  browser,
  page,
  request,
}) => {
  const { anh, thu, say, openAs } = await meet(request);
  const ofThu = await (await browser.newContext()).newPage();
  await openAs(ofThu, thu);
  await openAs(page, anh);
  await say('Không');
  await expect(bubble(page, 'Không')).toBeVisible(LIVE); // So its messages are stored here.
  // Read before the page is left, or "Delivered" below could still be about this message.
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  // Without loading the page again: the next message has to come as an event.
  await page.getByRole('link', { name: 'Write to somebody' }).click();
  await say('Một');
  await expect(row(page)).toContainText('1 unread message', LIVE);
  const delivered = log(ofThu).getByText('Delivered', { exact: true });
  await expect(delivered).toBeVisible(LIVE);
  await page.context().setOffline(true);
  await row(page).click();
  await expect(row(page)).not.toContainText('unread');
  await page.waitForTimeout(1_500); // Longer than a report waits for its turn.
  await expect(delivered).toBeVisible();
  await page.context().setOffline(false);
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible({ timeout: 40_000 });
});

test('what arrives below the place somebody has scrolled up to is not read yet', async ({
  browser,
  page,
  request,
}) => {
  const { anh, thu, say, openAs } = await meet(request);
  const ofThu = await (await browser.newContext()).newPage();
  await openAs(ofThu, thu);
  await openAs(page, anh);
  await say(`Dài${'\n.'.repeat(80)}`);
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  await log(page).hover();
  await page.mouse.wheel(0, -800);
  await say('Hai');
  await expect(page.getByRole('button', { name: '1 new message' })).toBeVisible(LIVE);
  await expect(log(ofThu).getByText('Delivered', { exact: true })).toBeVisible(LIVE);
  await expect(row(page)).toContainText('1 unread message');
  await page.getByRole('button', { name: '1 new message' }).click();
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  await expect(row(page)).not.toContainText('unread');
});
