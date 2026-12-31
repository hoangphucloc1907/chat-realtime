import { expect, test, type Browser, type Page } from '@playwright/test';
import { meet, signIn, type Account } from './account';

// STORY-0504: two people in browsers of their own, in front of the real servers (FR-062, FR-063, flow F08).

/** FR-062: opening and closing is seen within 10 s; the rest is for the machine that runs the tests. */
const CHANGE = { timeout: 14_000 };
/** The same for a connection that breaks. */
const LOSS = { timeout: 80_000 };

const header = (page: Page) => page.locator('main header');
const row = (page: Page, name: string) =>
  page.getByRole('navigation', { name: 'Conversations' }).getByRole('link', { name });

async function another(
  browser: Browser,
  openAs: (page: Page, who: Account) => Promise<void>,
  who: Account,
) {
  const context = await browser.newContext();
  const page = await context.newPage();
  await openAs(page, who);
  return { context, page };
}

test('comes online, stays with a second tab, and leaves', async ({ browser, page, request }) => {
  const { anh, thu, say, openAs, id } = await meet(request);
  await say('Hi');
  await openAs(page, anh);
  await expect(header(page)).toContainText('Offline', CHANGE); // Never here before.

  const ofThu = await another(browser, openAs, thu);
  await expect(header(page)).toContainText('Online', CHANGE);
  await expect(row(page, thu.name)).toContainText('Online');
  await expect(header(ofThu.page)).toContainText('Online', CHANGE);

  // The second tab takes the connection over, so the first one can go without a change.
  const second = await ofThu.context.newPage();
  await second.goto(`/c/${id}`);
  await expect(header(second)).toContainText('Online', CHANGE);
  await ofThu.page.close();
  const left = expect(header(page)).not.toContainText('Online', { timeout: 8_000 });
  await expect(left).rejects.toThrow();

  // A page that is loaded again does not flicker either.
  await second.reload();
  await expect(header(second)).toContainText('Online', CHANGE);
  await expect(header(page)).toContainText('Online');

  await second.close();
  await expect(header(page)).toContainText('Last seen just now', CHANGE);
  await expect(row(page, thu.name)).not.toContainText('Online');
  await ofThu.context.close();
});

test('hides and shows again, in both directions', async ({ browser, page, request }) => {
  const { anh, thu, say, openAs, id } = await meet(request);
  await say('Hi');
  await openAs(page, anh);
  const { page: ofThu, context } = await another(browser, openAs, thu);
  await expect(header(page)).toContainText('Online', CHANGE);
  await expect(header(ofThu)).toContainText('Online', CHANGE);

  await ofThu.getByRole('link', { name: 'Online status' }).click();
  const box = ofThu.getByRole('checkbox', { name: 'Hide my status' });
  await box.check();
  await expect(ofThu.getByText('Your status is hidden.')).toBeVisible();
  await expect(header(page)).toHaveText(new RegExp(`@${thu.username}$`), CHANGE);
  await expect(row(page, thu.name)).not.toContainText('Online');
  await expect(row(ofThu, anh.name)).not.toContainText('Online');

  // Nor after a reload, on either side.
  await page.reload();
  await expect(page.getByRole('textbox')).toBeVisible();
  await ofThu.goto(`/c/${id}`);
  await expect(ofThu.getByRole('textbox')).toBeVisible();
  await ofThu.waitForTimeout(3_000);
  await expect(header(page)).toHaveText(new RegExp(`@${thu.username}$`));
  await expect(header(ofThu)).toHaveText(new RegExp(`@${anh.username}$`));

  await ofThu.goto('/status');
  await expect(box).toBeChecked();
  await box.uncheck();
  await expect(ofThu.getByText('Others can see your status again.')).toBeVisible();
  await expect(header(page)).toContainText('Online', CHANGE);
  await expect(row(ofThu, anh.name)).toContainText('Online', CHANGE);
  await context.close();
});

/** Passes the WebSocket on until `cut` is called: then nothing gets through any more, and nobody is told. */
async function breakable(page: Page) {
  const lines: { isCut: boolean }[] = [];
  await page.routeWebSocket(/\/rt\/v1/, (ws) => {
    const line = { isCut: false };
    lines.push(line);
    const server = ws.connectToServer();
    ws.onMessage((message) => {
      if (!line.isCut) server.send(message);
    });
    server.onMessage((message) => {
      if (!line.isCut) ws.send(message);
    });
  });
  return {
    cut: () => {
      for (const line of lines) line.isCut = true;
    },
  };
}

test('@slow a connection that breaks is offline within 75 s', async ({
  browser,
  page,
  request,
}) => {
  test.setTimeout(150_000);
  const { anh, thu, openAs } = await meet(request);
  await openAs(page, anh);
  const context = await browser.newContext();
  const ofThu = await context.newPage();
  const network = await breakable(ofThu);
  await openAs(ofThu, thu);
  await expect(header(page)).toContainText('Online', CHANGE);

  // Neither can the page get a new connection.
  await ofThu.route('**/v1/realtime/tickets', (route) => route.abort());
  network.cut();
  await expect(header(page)).toContainText(/Last seen (just now|1 minute ago)/, LOSS);
  await context.close();
});

test('whoever loses the own connection sees no old status', async ({ browser, page, request }) => {
  const { anh, thu, openAs } = await meet(request);
  await openAs(page, anh);
  const { page: ofThu, context } = await another(browser, openAs, thu);
  await expect(header(page)).toContainText('Online', CHANGE);

  await page.context().setOffline(true);
  await expect(header(page)).toHaveText(new RegExp(`@${thu.username}$`));
  await ofThu.close();
  await page.waitForTimeout(12_000);
  await page.context().setOffline(false);
  await expect(header(page)).toContainText(/Last seen/, { timeout: 45_000 });
  await context.close();
});

test('on a phone, without the list', async ({ browser, request }) => {
  const { anh, thu, openAs } = await meet(request);
  const context = await browser.newContext({ viewport: { width: 320, height: 640 } });
  const page = await context.newPage();
  await openAs(page, anh);
  const other = await another(browser, openAs, thu);
  await expect(header(page)).toContainText('Online', CHANGE);
  const tooWide = () =>
    page.evaluate(() =>
      [...document.querySelectorAll('body *')]
        .filter((element) => element.getBoundingClientRect().right > innerWidth + 0.5)
        .map((element) => `${element.tagName} ${element.className} ${element.textContent}`),
    );
  expect(await tooWide()).toEqual([]);
  const status = header(page).getByText('Online', { exact: true });
  expect(await status.evaluate((it) => it.scrollWidth <= it.clientWidth)).toBe(true);
  await expect(status).toBeInViewport({ ratio: 1 });
  await signOutOf(other.page);
  await expect(header(page)).toContainText('Last seen', CHANGE);
  await signIn(other.page, thu);
  await expect(header(page)).toContainText('Online', CHANGE);
  await other.context.close();
  await context.close();
});

/** The gateway says of everybody that they were last seen at this time. */
const seenAt = (page: Page, time: string) =>
  page.routeWebSocket(/\/rt\/v1/, (ws) => {
    const server = ws.connectToServer();
    ws.onMessage((message) => {
      server.send(message);
    });
    server.onMessage((message) => {
      const frame = JSON.parse(String(message)) as { type: string; data: Record<string, unknown> };
      if (frame.type === 'presence')
        Object.assign(frame.data, { status: 'offline', last_seen_at: time });
      ws.send(JSON.stringify(frame));
    });
  });

for (const [locale, dated, recent] of [
  ['vi', /Hoạt động lần cuối 24 thg 12, 2025/, /Hoạt động \d+ ngày trước/],
  ['en', /Last seen on Dec 24, 2025/, /Last seen \d+ days ago/],
] as const) {
  test(`the whole status can be read at 320 px: ${locale}`, async ({ browser, request }) => {
    const { anh, openAs, id } = await meet(request);
    for (const [time, text] of [
      ['2025-12-24T08:00:00Z', dated],
      [new Date(Date.now() - 5.5 * 86_400_000).toISOString(), recent],
    ] as const) {
      const context = await browser.newContext({ viewport: { width: 320, height: 640 } });
      const page = await context.newPage();
      await seenAt(page, time);
      await openAs(page, anh);
      await page.evaluate((to) => {
        localStorage.setItem('chat-core.locale', to);
      }, locale);
      await page.goto(`/c/${id}`);
      const status = header(page).getByText(text);
      await expect(status).toBeVisible(CHANGE);
      // Every line of the text, inside of everything that could cut it off.
      const cut = await status.evaluate((element) => {
        const range = document.createRange();
        range.selectNodeContents(element);
        const lines = [...range.getClientRects()];
        const found: string[] = [];
        for (let around = element.parentElement; around; around = around.parentElement) {
          const box = around.getBoundingClientRect();
          if (getComputedStyle(around).overflowX === 'visible' && around !== document.body)
            continue;
          for (const line of lines) {
            if (line.left < box.left - 0.5 || line.right > box.right + 0.5)
              found.push([around.className, line.left, line.right, box.left, box.right].join(' '));
          }
        }
        return found;
      });
      expect(cut).toEqual([]);
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320);
      await context.close();
    }
  });
}

const signOutOf = (page: Page) => page.getByRole('button', { name: 'Sign out' }).click();
