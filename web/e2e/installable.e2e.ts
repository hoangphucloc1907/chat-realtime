import { cp, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { expect, type Page } from '@playwright/test';
import { iconSvg, PNG_ICONS } from '../vite/icon';
import { meet, openConversation, register, signIn, tokenOf } from './account';
import { test } from './test';

// STORY-0603: installable, never stuck in an old version, and whole on a small phone.

const controlled = (page: Page) =>
  page.waitForFunction(() => navigator.serviceWorker.controller !== null);

/** What the client is built into, served like in production, where a new version takes the place of the old one. */
async function serveCopy() {
  const folder = await mkdtemp(path.join(tmpdir(), 'chat-core-dist-'));
  await cp('dist', folder, { recursive: true });
  const types: Record<string, string> = {
    '.html': 'text/html',
    '.js': 'text/javascript',
    '.css': 'text/css',
    '.svg': 'image/svg+xml',
  };
  const answer = async (url: string) => {
    const file = path.extname(url) === '' ? 'index.html' : url;
    const body = await readFile(path.join(folder, file));
    return { body, type: types[path.extname(file)] ?? 'application/octet-stream' };
  };
  const server = createServer((request, response) => {
    void answer(new URL(request.url ?? '/', 'http://localhost').pathname).then(
      ({ body, type }) => {
        // As long as a browser may keep a worker that the server lets it keep. It must ask all the same.
        const isWorker = request.url === '/service-worker.js';
        const cache = isWorker ? 'max-age=86400' : 'no-cache';
        response.writeHead(200, { 'Content-Type': type, 'Cache-Control': cache }).end(body);
      },
      () => response.writeHead(404).end(),
    );
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const address = server.address();
  if (address === null || typeof address === 'string') throw new Error('No port');
  return {
    url: `http://localhost:${String(address.port)}/sign-in`,
    edit: async (file: string, change: (text: string) => string) => {
      const name = path.join(folder, file);
      await writeFile(name, change(await readFile(name, 'utf8')));
    },
    stop: async () => {
      server.closeAllConnections();
      server.close();
      await rm(folder, { recursive: true });
    },
  };
}

test('a new version is there with the next load, also with several tabs open', async ({
  context,
}) => {
  const site = await serveCopy();
  try {
    const [first, second] = [await context.newPage(), await context.newPage()];
    for (const page of [first, second]) {
      await page.goto(site.url);
      await controlled(page);
    }
    await site.edit('index.html', (html) => html.replace('<html', '<html data-version="2"'));
    await site.edit('service-worker.js', (js) => `${js}self.version = 2;`);

    await first.reload();
    await expect(first.locator('html')).toHaveAttribute('data-version', '2');
    // The new worker waits for no tab to close.
    await expect
      .poll(async () => {
        const [worker] = context.serviceWorkers().slice(-1);
        // A worker that is being replaced cannot be asked: ask again.
        return worker
          ?.evaluate(() => (self as unknown as { version?: number }).version)
          .catch(() => undefined);
      })
      .toBe(2);
    const states = () =>
      second.evaluate(async () => {
        const found = await navigator.serviceWorker.getRegistration();
        return [found?.waiting ?? null, found?.active?.state];
      });
    await expect.poll(states).toEqual([null, 'activated']);
    await second.reload();
    await expect(second.locator('html')).toHaveAttribute('data-version', '2');
  } finally {
    await site.stop();
  }
});

test('nothing goes through the worker or a cache of it: app, API, files', async ({
  page,
  request,
}) => {
  const { anh, say, openAs } = await meet(request);
  await say('Chào');
  await openAs(page, anh);
  await controlled(page);
  const seen: { url: string; isFromWorker: boolean }[] = [];
  const violations: string[] = [];
  page.on('response', (response) => {
    seen.push({ url: response.url(), isFromWorker: response.fromServiceWorker() });
  });
  page.on('console', (message) => {
    if (message.text().includes('Content Security Policy')) violations.push(message.text());
  });
  const socket = page.waitForEvent('websocket');
  await page.reload();
  await socket;
  await expect(page.getByRole('log').getByText('Chào')).toBeVisible();
  expect(seen.some(({ url }) => url.includes('/v1/'))).toBe(true);
  expect(seen.filter(({ isFromWorker }) => isFromWorker)).toEqual([]);
  expect(await page.evaluate(() => caches.keys())).toEqual([]);
  expect(violations).toEqual([]);
});

test('the browser can install it, with the icons of the mark', async ({ page, browserName }) => {
  test.skip(browserName !== 'chromium', 'Asks Chromium');
  await page.goto('/sign-in');
  await controlled(page);
  const client = await page.context().newCDPSession(page);
  const { errors, data } = await client.send('Page.getAppManifest');
  expect(errors).toEqual([]);
  const manifest = JSON.parse(data ?? '') as { name: string; display: string };
  expect(manifest).toMatchObject({ display: 'standalone', start_url: '/', id: '/' });
  expect(await page.title()).toContain(manifest.name);

  // The PNG files are made by hand (npm run icons), so they could be those of an older mark.
  for (const { file, size } of PNG_ICONS) {
    const difference = await page.evaluate(
      async ([png, svg, side]) => {
        const pixels = async (source: string) => {
          const image = new Image(side, side);
          image.src = source;
          await image.decode();
          const canvas = new OffscreenCanvas(side, side);
          const context = canvas.getContext('2d');
          context?.drawImage(image, 0, 0, side, side);
          return context?.getImageData(0, 0, side, side).data ?? new Uint8ClampedArray();
        };
        const [drawn, wanted] = [await pixels(png), await pixels(svg)];
        // The edges may be smoothed in another way; a shape or a colour that differs is far more.
        return drawn.filter((value, at) => Math.abs(value - (wanted[at] ?? 0)) > 64).length;
      },
      [`/icons/${file}`, '/icons/icon.svg', size] as const,
    );
    expect(difference, file).toBeLessThan(size);
  }
  expect(await (await page.request.get('/icons/icon.svg')).text()).toBe(iconSvg());
});

test('the bar of an installed app has the theme that was chosen', async ({ page }) => {
  await page.emulateMedia({ colorScheme: 'light' });
  await page.goto('/sign-in');
  const bar = () =>
    page.evaluate(
      () =>
        [...document.querySelectorAll<HTMLMetaElement>('meta[name="theme-color"]')].find(
          ({ media }) => matchMedia(media).matches,
        )?.dataset.theme,
    );
  expect(await bar()).toBe('light');
  await page.getByRole('button', { name: /dark/i }).click();
  expect(await bar()).toBe('dark');
  await page.reload();
  expect(await bar()).toBe('dark');
});

test('on a phone without edges nothing lies under the corners or the line at the bottom', async ({
  page,
  request,
  browserName,
}) => {
  test.skip(browserName !== 'chromium', 'Asks Chromium');
  await page.setViewportSize({ width: 390, height: 780 });
  const { anh, thu, openAs } = await meet(request);
  const headers = await tokenOf(request, anh);
  const { id: thuId } = (await (
    await request.get(`/v1/users/lookup?username=${thu.username}`, { headers })
  ).json()) as { id: string };
  const made = await request.post('/v1/conversations/groups', {
    headers,
    data: { title: 'Đà Lạt', member_ids: [thuId] },
  });
  const { id: groupId } = (await made.json()) as { id: string };
  await openAs(page, anh);
  const client = await page.context().newCDPSession(page);
  const insets = { top: 40, bottom: 34, left: 12, right: 12 };
  await client.send('Emulation.setSafeAreaInsetsOverride', { insets });
  const inside = async (what: ReturnType<Page['locator']>) => {
    await expect(async () => {
      const box = await what.boundingBox({ timeout: 1_000 });
      if (box === null) throw new Error('Not on screen');
      expect(box.x).toBeGreaterThanOrEqual(insets.left);
      expect(box.y).toBeGreaterThanOrEqual(insets.top);
      expect(box.x + box.width).toBeLessThanOrEqual(390 - insets.right);
      expect(box.y + box.height).toBeLessThanOrEqual(780 - insets.bottom);
    }).toPass({ timeout: 10_000 });
  };
  await inside(page.getByRole('button', { name: 'Send' }));
  await inside(page.getByRole('link', { name: 'Back to the list' }));
  await page.getByRole('link', { name: 'Back to the list' }).click();
  await inside(page.getByRole('button', { name: 'Settings' }));
  await inside(page.getByRole('link', { name: 'Write to somebody' }).first());
  await page.setViewportSize({ width: 780, height: 390 });
  await page.getByRole('button', { name: 'Settings' }).click();
  await expect(async () => {
    const box = await page.getByRole('group', { name: 'Settings' }).boundingBox();
    expect(box?.y).toBeGreaterThanOrEqual(insets.top);
  }).toPass();

  // So low that the dialog takes all there is.
  await page.setViewportSize({ width: 390, height: 300 });
  await openConversation(page, groupId);
  await page.getByRole('textbox').fill('Chào cả nhà');
  await page.getByRole('textbox').press('Enter');
  await page
    .getByRole('log')
    .getByRole('button', { name: /Sent|Delivered|Seen/ })
    .first()
    .click();
  await expect(async () => {
    const box = await page.getByRole('dialog').boundingBox();
    expect(box?.y).toBeGreaterThanOrEqual(insets.top);
    expect((box?.y ?? 0) + (box?.height ?? 300)).toBeLessThanOrEqual(300 - insets.bottom);
  }).toPass({ timeout: 5_000 });
});

test('the composer stays above a keyboard that lies over the page', async ({ page, request }) => {
  // As iOS does it, which no browser here can: the page keeps its height and less of it can be seen.
  await page.addInitScript(() => {
    const visible = Object.assign(new EventTarget(), {
      scale: 1,
      offsetTop: 0,
      height: innerHeight,
    });
    Object.defineProperty(window, 'visualViewport', { value: visible });
    Object.assign(window, {
      keyboard: (height: number, top: number) => {
        const isOther = visible.height !== innerHeight - height;
        visible.height = innerHeight - height;
        visible.offsetTop = top;
        visible.dispatchEvent(new Event(isOther ? 'resize' : 'scroll'));
      },
    });
  });
  const keyboard = (height: number, top = 0) =>
    page.evaluate(
      ([by, from]) => {
        (window as unknown as { keyboard: (by: number, from: number) => void }).keyboard(by, from);
      },
      [height, top] as const,
    );
  await page.setViewportSize({ width: 390, height: 780 });
  const { anh, say, openAs } = await meet(request);
  for (let number = 1; number <= 15; number++) await say(`Tin ${String(number)}`);
  await openAs(page, anh);
  const last = page.getByRole('log').getByText('Tin 15', { exact: true });
  await page.getByRole('textbox').fill('Chào');
  await page.getByRole('textbox').press('Enter');
  await expect(page.getByRole('log').getByText('Chào')).toBeInViewport();
  const bottom = async (what: ReturnType<Page['locator']>) => {
    const box = await what.boundingBox();
    return box === null ? Infinity : box.y + box.height;
  };

  await keyboard(300);
  await expect.poll(() => bottom(page.getByRole('button', { name: 'Send' }))).toBeLessThan(480);
  await expect.poll(() => bottom(last)).toBeLessThan(480);
  await expect(page.getByRole('heading', { level: 1 })).toBeInViewport();
  // Safari has moved the visible part down, without another size.
  await keyboard(300, 120);
  const name = page.getByRole('heading', { level: 1 });
  await expect.poll(async () => (await name.boundingBox())?.y).toBeGreaterThan(120);
  await expect.poll(() => bottom(page.getByRole('button', { name: 'Send' }))).toBeLessThan(600);
  // So little is left that a long message must not take all of it.
  await page.getByRole('textbox').fill('Chào\n'.repeat(12));
  await keyboard(480);
  const height = async () => (await page.getByRole('textbox').boundingBox())?.height;
  await expect.poll(height).toBeLessThanOrEqual(120);
  await page.getByRole('textbox').fill('');
  await keyboard(0);
  await expect.poll(() => bottom(page.getByRole('button', { name: 'Send' }))).toBeGreaterThan(700);

  // A field near the end of a page that scrolls.
  await page.goto('/password');
  const field = page.getByLabel('New password', { exact: true });
  await field.focus();
  // Without scrolling it would be hidden.
  const hidden = 780 - (await bottom(field)) + 24;
  await keyboard(hidden);
  await expect.poll(() => bottom(field)).toBeLessThanOrEqual(780 - hidden);
});

test('signing in works from the smallest phone, without scrolling sideways', async ({
  page,
  request,
}) => {
  await page.setViewportSize({ width: 320, height: 480 });
  await signIn(page, await register(request));
  await expect(page.getByRole('button', { name: 'Settings' })).toBeInViewport();
  for (const path of ['/', '/new', '/picture', '/status', '/password']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    const wider = await page.evaluate(
      () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
    );
    expect(wider, path).toBe(0);
    if (path !== '/') {
      await expect(page.getByRole('link', { name: 'Back to the list' })).toBeVisible();
    }
  }
});
