import { expect, type APIRequestContext, type Page } from '@playwright/test';
import {
  choose,
  expectSignedIn,
  expectSignedOut,
  linkFor,
  meet,
  register,
  signIn,
} from './account';
import { test } from './test';

const NEW = 'another long sentence 2026';

async function askForLink(page: Page, request: APIRequestContext, email: string) {
  await page.goto('/sign-in');
  await page.getByRole('link', { name: 'Forgot password?' }).click();
  // The sign-in page has a field with the same label.
  await expect(page.getByRole('heading', { name: 'Forgotten password' })).toBeVisible();
  await page.getByLabel('Email').fill(email);
  await page.getByRole('button', { name: 'Send link' }).click();
  await expect(
    page.getByRole('heading', { name: 'Open your email to set a new password' }),
  ).toBeVisible();
  return linkFor(request, email, 'reset-password');
}
const setPassword = async (page: Page, password = NEW) => {
  await page.getByLabel('New password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Set new password' }).click();
};
const expectNotice = (page: Page) =>
  expect(page.getByText('Your new password is set. Sign in with it.')).toBeVisible();

test('forgotten password: ask, open the email, set, sign in; the token stays nowhere (FR-005)', async ({
  page,
  request,
}) => {
  const seen: string[] = [];
  page.on('console', (message) => seen.push(message.text()));
  page.on('request', (sent) => seen.push(sent.url(), sent.headers().referer ?? ''));
  const account = await register(request);
  const link = await askForLink(page, request, account.email);
  const token = link.split('#token=')[1] ?? '';
  expect(token.length).toBeGreaterThan(20);

  await page.goto(link);
  await expect(page.getByLabel('New password', { exact: true })).toBeVisible();
  const readable = () =>
    page.evaluate(() =>
      JSON.stringify([
        Object.entries(localStorage),
        Object.entries(sessionStorage),
        document.cookie,
        location.href,
        history.state,
        document.documentElement.outerHTML,
      ]),
    );
  expect(await readable()).not.toContain(token);
  await setPassword(page);
  await expectNotice(page);
  expect(await readable()).not.toContain(token);
  // The browser names the address that was opened itself, with the part that is never sent.
  expect(seen.filter((text) => text !== link).join('\n')).not.toContain(token);

  await page.getByLabel('Email').fill(account.email);
  await page.getByLabel('Password', { exact: true }).fill(account.password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByText('Incorrect email or password.')).toBeVisible();
  await page.getByLabel('Password', { exact: true }).fill(NEW);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expectSignedIn(page);

  await page.goto(link);
  await expect(page.getByRole('heading', { name: 'This link no longer works' })).toBeVisible();
});

test('an unknown email gets the same screen', async ({ page, request }) => {
  const known = await register(request);
  const screens: string[] = [];
  for (const email of [known.email, `e2e-nobody-${known.username}@example.test`]) {
    await page.goto('/forgot-password');
    await page.getByLabel('Email').fill(email);
    await page.getByRole('button', { name: 'Send link' }).click();
    await expect(page.getByRole('button', { name: 'Send again' })).toBeVisible();
    screens.push((await page.locator('main').innerText()).replace(email, '…'));
  }
  expect(screens[0]).toBe(screens[1]);
});

test('a reset whose answer is lost says that the password may have been changed', async ({
  page,
  request,
}) => {
  const anh = await register(request);
  await page.goto(await askForLink(page, request, anh.email));
  await page.route(
    '**/v1/auth/password/reset',
    async (route) => {
      await route.fetch();
      await route.abort();
    },
    { times: 1 },
  );
  await setPassword(page);
  await expect(page.getByRole('alert')).toContainText('No connection to the server');
  await page.getByRole('button', { name: 'Set new password' }).click();
  await expect(
    page.getByRole('heading', { name: 'Your password may have been changed' }),
  ).toBeVisible();
  await signIn(page, { ...anh, password: NEW });
});

test('double clicks send one reset, and a second tab that is signed in is signed out', async ({
  context,
  page,
  request,
}) => {
  const { anh, openAs, say } = await meet(request);
  await openAs(page, anh);
  await say('Secret');
  await expect(page.getByRole('log').getByText('Secret')).toBeVisible();
  const other = await context.newPage();
  let resets = 0;
  other.on('request', (sent) => {
    if (sent.url().endsWith('/password/reset')) resets++;
  });
  await other.goto('/forgot-password'); // Also while signed in.
  await other.getByLabel('Email').fill(anh.email);
  await other.getByRole('button', { name: 'Send link' }).click();
  await other.goto(await linkFor(request, anh.email, 'reset-password'));
  await other.getByLabel('New password', { exact: true }).fill(NEW);
  await other.getByRole('button', { name: 'Set new password' }).dblclick();
  await expectNotice(other);
  expect(resets).toBe(1);
  // Within the 5 s of QS-014, through the WebSocket.
  await expectSignedOut(page);
  await expect(page.getByText('Your session has ended.')).toBeVisible();
  await signIn(other, { ...anh, password: NEW });
  await expectSignedIn(page);
});

test('changing the password: a wrong one, then the right one; other devices sign in again (FR-009)', async ({
  browser,
  page,
  request,
}) => {
  const anh = await register(request);
  await signIn(page, anh);
  const phone = await (await browser.newContext()).newPage();
  await signIn(phone, anh);
  const sent: string[] = [];
  page.on('request', (each) => sent.push(new URL(each.url()).pathname));

  await choose(page, 'Change password');
  await page.getByLabel('Current password', { exact: true }).fill('not the password');
  await page.getByLabel('New password', { exact: true }).fill(NEW);
  await page.getByRole('button', { name: 'Change password' }).click();
  await expect(page.getByText('The current password is wrong.')).toBeVisible();
  await expect(page.getByLabel('Current password', { exact: true })).toBeFocused();
  expect(sent.filter((path) => path.endsWith('/refresh'))).toEqual([]);
  expect(sent.filter((path) => path.endsWith('/password/change'))).toHaveLength(1);

  await page.getByLabel('Current password', { exact: true }).fill(anh.password);
  await page.getByRole('button', { name: 'Change password' }).dblclick();
  await expect(
    page.getByText('Password changed. Your other devices have been signed out.'),
  ).toBeVisible();
  await expect(page.getByLabel('Current password', { exact: true })).toHaveValue('');
  await expect(page.getByLabel('New password', { exact: true })).toHaveValue('');
  expect(sent.filter((path) => path.endsWith('/password/change'))).toHaveLength(2);
  await expectSignedOut(phone);
  await page.reload();
  await expectSignedIn(page);
  await signIn(phone, { ...anh, password: NEW });
});
