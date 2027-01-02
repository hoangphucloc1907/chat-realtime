import { test as base, type BrowserContext, type Page } from '@playwright/test';
import { HARD } from './hard.ts';

// What every browser test imports instead of `@playwright/test`, so that the hard mode reaches all of its pages.

const hardened = new WeakSet<BrowserContext>();
/** Before the first page of a context is opened. */
async function harden(context: BrowserContext, isCalm: boolean) {
  if (isCalm || hardened.has(context)) return;
  hardened.add(context);
  if (HARD.has('cpu')) {
    const slowDown = async (page: Page) => {
      const cdp = await context.newCDPSession(page);
      await cdp.send('Emulation.setCPUThrottlingRate', { rate: 6 });
    };
    // A page that has gone again needs nothing.
    context.on('page', (page) => void slowDown(page).catch(() => undefined));
  }
  if (HARD.has('reread')) {
    await context.addInitScript(() => {
      setInterval(() => {
        dispatchEvent(new Event('offline'));
        dispatchEvent(new Event('online'));
      }, 1_000);
    });
  }
}

interface Options {
  /** For tests that stop a page themselves: neither a slow processor nor a list that is read again. */
  isCalm: boolean;
}

interface Opened {
  contexts: BrowserContext[];
  isCalm: boolean;
}

export const test = base.extend<Options & { ofThisTest: undefined }, { opened: Opened }>({
  isCalm: [false, { option: true }],
  // The contexts that a test opens itself, next to the one of its `page`.
  opened: [
    async ({ browser }, run) => {
      const opened: Opened = { contexts: [], isCalm: false };
      const open = browser.newContext.bind(browser);
      browser.newContext = async (options) => {
        const context = await open(options);
        opened.contexts.push(context);
        await harden(context, opened.isCalm);
        return context;
      };
      await run(opened);
      browser.newContext = open;
    },
    { scope: 'worker', auto: true },
  ],
  ofThisTest: [
    async ({ opened, isCalm }, run) => {
      opened.isCalm = isCalm;
      await run(undefined);
      // Or their pages would go on beside all later tests: each keeps a connection, asks for its list and draws.
      await Promise.all(opened.contexts.splice(0).map((context) => context.close()));
    },
    { auto: true },
  ],
  context: async ({ context, isCalm }, run) => {
    await harden(context, isCalm);
    await run(context);
  },
});
