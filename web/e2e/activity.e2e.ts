import { expect, type Page } from '@playwright/test';
import { meet } from './account';
import { test } from './test';

// STORY-0505, BR-020: the frames that a real browser sends about the page that somebody has in front of them. Its tabs
// share one connection, so the tab that sends is often not the one that somebody looks at.

/** To Playwright every page is in front. */
const look = (page: Page, visibility: 'visible' | 'hidden') =>
  page.evaluate((state) => {
    Object.defineProperty(document, 'visibilityState', { value: state, configurable: true });
    document.dispatchEvent(new Event('visibilitychange'));
  }, visibility);
/** Longer than the pause before `hidden`. */
const SETTLED = 2_000;

test('any visible tab counts, and going from one to another sends nothing', async ({
  context,
  page,
  request,
}) => {
  const states: string[] = [];
  context.on('page', (opened) => {
    listen(opened);
  });
  function listen(opened: Page) {
    opened.on('websocket', (socket) => {
      socket.on('framesent', ({ payload }) => {
        const frame = JSON.parse(String(payload)) as { type: string; data: { state: string } };
        if (frame.type === 'activity') states.push(frame.data.state);
      });
    });
  }
  listen(page);
  // Signing in loads the page twice, and each time it has a connection of its own.
  page.on('framenavigated', () => (states.length = 0));
  const met = await meet(request);
  await met.openAs(page, met.anh);
  await expect.poll(() => states).toEqual(['visible']);

  const second = await context.newPage();
  await second.goto(page.url());
  await expect(second.getByRole('textbox')).toBeVisible();
  // The tab with the connection goes into the background, and somebody goes to and fro.
  await look(page, 'hidden');
  for (let turn = 0; turn < 3; turn++) {
    await look(second, 'hidden');
    await look(page, 'visible');
    await look(page, 'hidden');
    await look(second, 'visible');
  }
  await page.waitForTimeout(SETTLED);
  expect(states).toEqual(['visible']);

  // The visible one closes: nobody has the browser in front of them any more.
  await second.close();
  await expect.poll(() => states).toEqual(['visible', 'hidden']);
  await look(page, 'visible');
  await expect.poll(() => states).toEqual(['visible', 'hidden', 'visible']);

  // The connection moves to another tab, which says it again.
  const third = await context.newPage();
  await third.goto(page.url());
  await expect(third.getByRole('textbox')).toBeVisible();
  await page.close();
  await expect.poll(() => states).toEqual(['visible', 'hidden', 'visible', 'visible']);
});
