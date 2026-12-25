import { expect, test } from '@playwright/test';
import { expectSignedIn, expectSignedOut, invent, linkFor } from './account';

test('register, open the email, complete the account, reload, sign out', async ({
  page,
  request,
}) => {
  const violations: string[] = [];
  page.on('console', (message) => {
    if (/Content Security Policy/i.test(message.text())) violations.push(message.text());
  });
  const { email, password, name, username } = invent();

  await page.goto('/register');
  await page.getByLabel('Email').fill(email);
  await page.getByRole('button', { name: 'Send verification link' }).click();
  await expect(page.getByRole('heading', { name: 'Open your email to verify it' })).toBeVisible();

  const link = await linkFor(request, email);
  await page.goto(link);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByLabel('Display name').fill(name);
  await page.getByLabel('Username').fill(username);
  await page.getByRole('button', { name: 'Start messaging' }).click();
  await expectSignedIn(page);
  await expect(page.getByText(name)).toBeVisible();

  await page.reload();
  await expectSignedIn(page);

  // Nothing that a script could read is a secret.
  const readable = await page.evaluate(() =>
    JSON.stringify([
      Object.entries(localStorage),
      Object.entries(sessionStorage),
      document.cookie,
      location.href,
      history.state,
    ]),
  );
  expect(readable).toContain('chat-core.device');
  for (const secret of ['eyJ', email, password, link.split('=')[1] ?? link]) {
    expect(readable).not.toContain(secret);
  }

  await page.getByRole('button', { name: 'Sign out' }).click();
  await expectSignedOut(page);
  await page.reload();
  await expectSignedOut(page);

  await page.goto(link);
  await expect(page.getByRole('heading', { name: 'This link no longer works' })).toBeVisible();
  expect(violations).toEqual([]);
});
