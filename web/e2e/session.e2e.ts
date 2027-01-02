import { expect, type BrowserContext, type Page } from '@playwright/test';
import {
  expectSignedIn,
  expectSignedOut,
  invent,
  linkFor,
  register,
  signIn,
  signOut,
} from './account';
import { test } from './test';

const REFRESH = '**/v1/auth/refresh';
/** From this age on the server replaces a refresh token when it is used (ADR-0030: 20 s). */
const OLD_ENOUGH = 21_000;
/** After this a replaced token ends the session (ADR-0030: 10 s). */
const GRACE = 11_000;

/** Counts the refreshes of all tabs, and how many ran at the same time. */
function watchRefreshes(context: BrowserContext) {
  const seen = { all: 0, atOnce: 0, replaced: 0 };
  let running = 0;
  const isRefresh = (url: string) => url.endsWith('/v1/auth/refresh');
  context.on('request', (request) => {
    if (!isRefresh(request.url())) return;
    seen.all++;
    seen.atOnce = Math.max(seen.atOnce, ++running);
  });
  context.on('requestfinished', async (request) => {
    if (!isRefresh(request.url())) return;
    running--;
    const headers = await (await request.response())?.allHeaders();
    if (headers?.['set-cookie'] !== undefined) seen.replaced++;
  });
  return seen;
}

/** What a request from somewhere else needs to act for the session of this browser. */
async function sessionOf(context: BrowserContext) {
  const [cookie] = await context.cookies('https://localhost/v1/auth');
  return {
    cookie: `${cookie?.name ?? ''}=${cookie?.value ?? ''}`,
    origin: 'http://localhost:4173',
  };
}

/** Lets the time of the page pass until its access token has to be replaced. The server does not notice. */
async function letTokenExpire(page: Page) {
  await page.clock.fastForward('05:00');
}

test('three tabs that refresh at once stay signed in', async ({ context, page, request }) => {
  test.slow();
  await signIn(page, await register(request));
  const tabs = [page, await context.newPage(), await context.newPage()];
  await page.waitForTimeout(OLD_ENOUGH);
  // Slow enough that the tabs would overlap without the lock.
  await context.route(REFRESH, async (route) => {
    await new Promise((resolve) => setTimeout(resolve, 500));
    await route.continue();
  });
  const seen = watchRefreshes(context);

  await Promise.all(tabs.map((tab) => tab.goto('/')));
  for (const tab of tabs) await expectSignedIn(tab);
  await expect.poll(() => seen).toEqual({ all: 3, atOnce: 1, replaced: 1 });

  // Whoever had kept the replaced cookie would end the session now.
  await page.waitForTimeout(GRACE);
  await Promise.all(tabs.map((tab) => tab.reload()));
  for (const tab of tabs) await expectSignedIn(tab);
});

test('a lost answer does not end the session', async ({ context, page, request }) => {
  await signIn(page, await register(request));
  await page.waitForTimeout(OLD_ENOUGH);
  let lost: Response | undefined;
  await context.route(
    REFRESH,
    async (route) => {
      // The server handles the request, and neither its answer nor the new cookie arrives.
      const headers = await route.request().allHeaders();
      lost = await fetch(route.request().url(), {
        method: 'POST',
        headers: { cookie: headers.cookie ?? '', origin: headers.origin ?? '' },
      });
      await route.abort('connectionreset');
    },
    { times: 1 },
  );
  await page.reload();

  await expectSignedIn(page);
  expect(lost?.status).toBe(200);
  expect(lost?.headers.get('set-cookie')).toContain('chatcore_refresh');
  await page.waitForTimeout(GRACE);
  await page.reload();
  await expectSignedIn(page);
});

test('a refresh that fails while offline is no sign-out', async ({ context, page, request }) => {
  await page.clock.install();
  await signIn(page, await register(request));
  await context.setOffline(true);
  const failed = page.waitForEvent('requestfailed');
  await letTokenExpire(page);
  await failed;
  await expectSignedIn(page);

  const back = page.waitForResponse(REFRESH);
  await context.setOffline(false);
  expect((await back).status()).toBe(200);
  await expectSignedIn(page);
});

test('a session that was ended elsewhere leads to sign-in and says so', async ({
  context,
  page,
  request,
}) => {
  await page.clock.install();
  await signIn(page, await register(request));
  const ended = await request.post('/v1/auth/logout', { headers: await sessionOf(context) });
  expect(ended.status()).toBe(204);

  await letTokenExpire(page);
  await expectSignedOut(page);
  await expect(page.getByText('Your session has ended.')).toBeVisible();
});

test('signing out in one tab signs the others out, and signing in brings them back', async ({
  context,
  page,
  request,
}) => {
  const account = await register(request);
  await signIn(page, account);
  const other = await context.newPage();
  await other.goto('/');
  await expectSignedIn(other);

  await signOut(page);
  await expectSignedOut(page);
  await expectSignedOut(other);
  await expect(other.getByText('Your session has ended.')).toBeHidden();

  await signIn(page, account);
  await expectSignedIn(other);
});

test('a double click on sign-in sends one request', async ({ page, request }) => {
  const account = await register(request);
  const sent: string[] = [];
  page.on('request', (each) => {
    if (each.url().endsWith('/v1/auth/login')) sent.push(each.url());
  });
  await page.goto('/sign-in');
  await page.getByLabel('Email').fill(account.email);
  await page.getByLabel('Password', { exact: true }).fill(account.password);
  await page.getByRole('button', { name: 'Sign in' }).dblclick();
  await expectSignedIn(page);
  expect(sent).toHaveLength(1);
});

test('completing another account ends the session of the first one', async ({
  context,
  page,
  request,
}) => {
  await signIn(page, await register(request));
  const first = await sessionOf(context);
  const { email, password, name, username } = invent();
  await request.post('/v1/auth/register', { data: { email, locale: 'en' } });

  await page.goto(await linkFor(request, email));
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByLabel('Display name').fill(name);
  await page.getByLabel('Username').fill(username);
  await page.getByRole('button', { name: 'Start messaging' }).click();
  await expectSignedIn(page);
  await expect(page.getByText(name)).toBeVisible();

  const refused = await request.post('/v1/auth/refresh', { headers: first });
  expect(refused.status()).toBe(401);
});
