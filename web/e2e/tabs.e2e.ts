import { expect, type BrowserContext, type Page, type Request } from '@playwright/test';
import { atRest, expectSignedOut, meet, openConversation, signOut } from './account';
import { test } from './test';

// STORY-0405: the tabs of one browser share one connection, with the locks, channels and tabs of a real browser.

const log = (page: Page) => page.getByRole('log', { name: 'Messages' });
const texts = (page: Page) => log(page).locator('p[dir]');
const header = (page: Page) => page.locator('main header');
/** Shorter than the 15 s after which a page without a connection asks. */
const LIVE = { timeout: 5_000 };

/**
 * The connections of each tab that the gateway has welcomed, whether the last one is still open, and how many answers of
 * the API are on their way.
 */
function watch(page: Page) {
  const seen = { opened: 0, isOpen: false, asking: 0 };
  const count = (by: number) => (request: Request) => {
    if (new URL(request.url()).pathname.startsWith('/v1/')) seen.asking += by;
  };
  page.on('request', count(1));
  page.on('requestfinished', count(-1));
  page.on('requestfailed', count(-1));
  page.on('websocket', (socket) => {
    if (!socket.url().includes('/rt/v1')) return;
    socket.on('framereceived', ({ payload }) => {
      if (!String(payload).includes('"hello_ok"')) return;
      seen.opened++;
      seen.isOpen = true;
    });
    socket.on('close', () => (seen.isOpen = false));
  });
  return seen;
}
type Seen = ReturnType<typeof watch>;
const open = (all: Seen[]) => all.filter(({ isOpen }) => isOpen).length;

async function openTabs(context: BrowserContext, id: string, count: number) {
  const tabs: { page: Page; seen: Seen }[] = [];
  for (let number = 0; number < count; number++) {
    const page = await context.newPage();
    tabs.push({ page, seen: watch(page) });
  }
  // At the same moment.
  await Promise.all(tabs.map(({ page }) => page.goto(`/c/${id}`)));
  for (const { page } of tabs) await expect(page.getByRole('textbox')).toBeVisible();
  await expect.poll(() => open(tabs.map(({ seen }) => seen))).toBe(1);
  return tabs;
}
/** The tab with the connection first. */
const byConnection = <Tab extends { seen: Seen }>(tabs: Tab[]) => {
  const [first, ...others] = tabs.toSorted((a, b) => Number(b.seen.isOpen) - Number(a.seen.isOpen));
  if (first === undefined) throw new Error('No tabs');
  return { first, others };
};

/** What the page has shown about somebody since now, every change of it. */
async function recordStatus(page: Page) {
  await page.evaluate(() => {
    const element = document.querySelector('main header');
    if (element === null) throw new Error('No header');
    const seen: string[] = [element.textContent];
    Object.assign(window, { seen });
    new MutationObserver(() => seen.push(element.textContent)).observe(element, {
      subtree: true,
      childList: true,
      characterData: true,
    });
  });
  return () => page.evaluate(() => (window as unknown as { seen: string[] }).seen);
}

/**
 * Nothing runs in this tab any more, while it keeps its locks and its connection. The debugger does it, because a browser
 * freezes only tabs in the background, and to the tests every tab is in front. Returns how to go on.
 */
async function stop(page: Page, isTold = false) {
  const cdp = await page.context().newCDPSession(page);
  await cdp.send('Debugger.enable');
  const paused = new Promise((resolve) => cdp.once('Debugger.paused', resolve));
  void page
    .evaluate(async (isTold) => {
      if (isTold) document.dispatchEvent(new Event('freeze'));
      // What follows from it without waiting for anything still happens, as in a browser.
      for (let turn = 0; turn < 100; turn++) await Promise.resolve();
      // eslint-disable-next-line no-debugger -- It is what stops the tab.
      debugger;
    }, isTold)
    .catch(() => undefined);
  await paused;
  return () => cdp.send('Debugger.resume');
}

const ENDS = {
  closes: async (page: Page) => {
    await page.close();
  },
  crashes: async (page: Page) => {
    const cdp = await page.context().newCDPSession(page);
    void cdp.send('Page.crash').catch(() => undefined);
    await page.waitForEvent('crash');
  },
  'is frozen': async (page: Page) => {
    await stop(page, true); // The browser says so first.
  },
  'is frozen without a word': async (page: Page) => {
    await stop(page);
  },
};

// A tab that the debugger stops shares its process with the others. With a processor that is slowed down as well, their
// timers hardly run, and a tab that is always storing something would be stopped in the middle of it, which a browser does
// not do (see below). So these tests are the same in the hard mode, except for late answers.
for (const [how, end] of Object.entries(ENDS)) {
  test.describe(() => {
    test.use({ isCalm: how.startsWith('is frozen') });
    test(`three tabs, and the one with the connection ${how}: another one goes on`, async ({
      browser,
      page: viewer,
      request,
    }) => {
      test.setTimeout(120_000);
      const { id, anh, thu, say, openAs } = await meet(request);
      await openAs(viewer, thu);
      const context = await browser.newContext();
      const starter = await context.newPage();
      await openAs(starter, anh);
      const tabs = await (async () => {
        await starter.close();
        return openTabs(context, id, 3);
      })();
      await expect(header(viewer)).toContainText('Online', { timeout: 14_000 });
      await say('1');
      for (const { page } of tabs) await expect(texts(page)).toHaveText(['1'], LIVE);

      // A browser freezes a tab that has been at rest for long, not one that is still storing what it has just received: that
      // would hold up the store for all of them.
      await viewer.waitForTimeout(2_000);
      const history = await recordStatus(viewer);
      const { first, others } = byConnection(tabs);
      await end(first.page);
      // While nobody has the connection, or nobody knows yet that it is dead.
      for (const text of ['2', '3', '4']) await say(text);
      const [other] = others;
      if (other === undefined) throw new Error('No other tab');
      await other.page.getByRole('textbox').fill('5');
      await other.page.getByRole('textbox').press('Enter');

      await expect.poll(() => open(others.map(({ seen }) => seen)), { timeout: 40_000 }).toBe(1);
      for (const { page } of others) {
        await expect(async () => {
          expect((await texts(page).allTextContents()).sort()).toEqual(['1', '2', '3', '4', '5']);
        }).toPass(LIVE);
      }
      await say('6');
      for (const { page } of others) await expect(texts(page).last()).toHaveText('6', LIVE);
      // Longer than a closed connection counts (5 s), a silent one (60 s) counts from its last ping.
      await viewer.waitForTimeout(how === 'is frozen without a word' ? 45_000 : 12_000);
      for (const shown of await history()) expect(shown).toContain('Online');
      expect(others.map(({ seen }) => seen.opened).sort()).toEqual([0, 1]);
      await context.close();
    });
  });
}

test.describe(() => {
  test.use({ isCalm: true });
  test('a frozen tab that wakes up is complete, and does not take the connection back', async ({
    context,
    page,
    request,
  }) => {
    test.setTimeout(90_000);
    const { id, anh, say, openAs } = await meet(request);
    await openAs(page, anh);
    await page.goto('about:blank');
    const tabs = await openTabs(context, id, 2);
    const { first, others } = byConnection(tabs);
    await page.waitForTimeout(2_000); // As above.
    const goOn = await stop(first.page);
    await expect.poll(() => open(others.map(({ seen }) => seen)), { timeout: 40_000 }).toBe(1);
    for (const text of ['1', '2']) await say(text);
    await goOn();
    await expect(texts(first.page)).toHaveText(['1', '2'], LIVE);
    await say('3');
    for (const { page: each } of tabs) await expect(texts(each)).toHaveText(['1', '2', '3'], LIVE);
    expect(tabs.map(({ seen }) => seen.opened)).toEqual([1, 1]);
  });

  test('a frozen tab leaves the store alone, or the others could not write any more', async ({
    context,
    page,
    request,
  }) => {
    await context.addInitScript(() => {
      const begin = Reflect.get(IDBDatabase.prototype, 'transaction') as (
        ...all: unknown[]
      ) => unknown;
      const seen = { transactions: 0 };
      Object.assign(window, { seen });
      Object.assign(IDBDatabase.prototype, {
        transaction(this: IDBDatabase, ...all: unknown[]) {
          seen.transactions++;
          return Reflect.apply(begin, this, all);
        },
      });
    });
    const { id, anh, say, openAs } = await meet(request);
    await openAs(page, anh);
    await page.goto('about:blank');
    const tabs = await openTabs(context, id, 2);
    const { first, others } = byConnection(tabs);
    await page.waitForTimeout(2_000);
    const count = () =>
      first.page.evaluate(() => (window as unknown as { seen: { transactions: number } }).seen);
    // Only the event comes here, the page itself goes on. So nothing that it has asked the API for may still be on its way,
    // or the answer would be stored, which a page that is really frozen does not do.
    await expect(async () => {
      expect(first.seen.asking).toBe(0);
      await atRest(first.page);
      expect(first.seen.asking).toBe(0);
    }).toPass({ timeout: 15_000 });
    // A frozen page in Chrome still hears what other tabs say; only the answers of the database do not come any more.
    await first.page.evaluate(() => document.dispatchEvent(new Event('freeze')));
    const before = await count();
    await expect.poll(() => open(others.map(({ seen }) => seen))).toBe(1);
    for (const text of ['1', '2', '3']) {
      await say(text);
      for (const { page: each } of others) await expect(texts(each).last()).toHaveText(text, LIVE);
    }
    expect(await count()).toEqual(before);
    await first.page.evaluate(() => document.dispatchEvent(new Event('resume')));
    await expect(texts(first.page)).toHaveText(['1', '2', '3'], LIVE);
  });
});

test('signing out in a tab without the connection ends it for all of them', async ({
  context,
  page,
  request,
}) => {
  const { id, anh, openAs } = await meet(request);
  await openAs(page, anh);
  await page.goto('about:blank');
  const tabs = await openTabs(context, id, 3);
  const [other] = byConnection(tabs).others;
  if (other) await signOut(other.page);
  for (const { page: each } of tabs) await expectSignedOut(each);
  await page.waitForTimeout(3_000);
  expect(open(tabs.map(({ seen }) => seen))).toBe(0);
  expect(tabs.map(({ seen }) => seen.opened).sort()).toEqual([0, 0, 1]);
});

for (const missing of ['locks', 'BroadcastChannel']) {
  test(`without ${missing} the app works, and the tab that is looked at last is live`, async ({
    context,
    page,
    request,
  }) => {
    test.setTimeout(90_000);
    await context.addInitScript((name) => {
      Reflect.deleteProperty(name === 'locks' ? Navigator.prototype : globalThis, name);
    }, missing);
    const { id, anh, say, openAs } = await meet(request);
    await openAs(page, anh);
    const second = await context.newPage();
    const seen = watch(second);
    await openConversation(second, id);
    await expect.poll(() => seen.isOpen).toBe(true);
    await say('1');
    await expect(texts(second)).toHaveText(['1'], LIVE);
    await second.getByRole('textbox').fill('2');
    await second.getByRole('textbox').press('Enter');
    await expect(texts(second)).toHaveText(['1', '2'], LIVE);
    // A gateway closes the older connection at its next ping (25 s) when the newer one is at another gateway. From then on
    // the tab asks every 15 s.
    await expect(texts(page)).toHaveText(['1', '2'], { timeout: 45_000 });
    await expect(second.getByText('Sent', { exact: true })).toBeVisible();
  });
}
