import { statSync } from 'node:fs';
import { expect, type Page } from '@playwright/test';
import { choose, meet, signIn, signOut } from './account';
import { gif, pdf, picture } from './pictures';
import { test } from './test';

// STORY-0704, UJ-05: pictures and files between two people, with the real storage and the real processing.

const LIVE = { timeout: 15_000 };
const log = (page: Page) => page.getByRole('log', { name: 'Messages' });
const input = (page: Page) => page.locator('form input[type=file]');
const write = (page: Page) => page.getByRole('textbox');
const images = (page: Page) => log(page).locator('img');
const png = (name: string, width = 600, height = 400) => ({
  name,
  mimeType: 'image/png',
  buffer: picture(width, height, [15, 90, 90]),
});
const document = (name: string, buffer = pdf()) => ({ name, mimeType: 'application/pdf', buffer });
const toStorage = (bucket: string) => (url: URL) => url.pathname.split('/')[1] === bucket;
/** An upload that does not get anywhere. */
const never = () => new Promise<void>(() => undefined);
/** Every picture on screen has been loaded. */
const expectLoaded = (page: Page, count: number) =>
  expect
    .poll(
      () =>
        images(page).evaluateAll(
          (all) => all.filter((image) => (image as HTMLImageElement).naturalWidth > 0).length,
        ),
      LIVE,
    )
    .toBe(count);

test('a picture with a caption and a file arrive, open and can be saved (UJ-05)', async ({
  browser,
  page,
  request,
}) => {
  const { anh, thu, openAs } = await meet(request);
  const ofThu = await (await browser.newContext()).newPage();
  await openAs(page, anh);
  await openAs(ofThu, thu);
  await input(page).setInputFiles(png('IMG_2041.png'));
  await write(page).fill('This morning');
  await write(page).press('Enter');
  await input(page).setInputFiles(document('Kế hoạch "cuối".pdf', pdf(500_000)));
  await page.getByRole('button', { name: 'Send', exact: true }).click();

  const open = ofThu.getByRole('button', { name: /^Open the picture Ngọc Ánh .* sent at/ });
  await expect(open).toBeVisible(LIVE);
  await expect(log(ofThu).getByText('This morning')).toBeVisible();
  await expectLoaded(ofThu, 1);
  // The name of the file is nothing for a reader.
  await expect(ofThu.getByText('IMG_2041.png')).toHaveCount(0);
  await expect(ofThu.getByRole('navigation').getByRole('link').first()).toContainText('Kế hoạch');

  await open.click();
  const viewer = ofThu.getByRole('dialog', { name: 'Picture' });
  await expect(viewer.getByText('This morning')).toBeVisible();
  const shut = viewer.getByRole('button', { name: 'Close' });
  await expect(shut).toBeFocused();
  await ofThu.keyboard.press('Shift+Tab');
  await expect(viewer.getByRole('button', { name: 'Download the picture' })).toBeFocused();
  await ofThu.keyboard.press('Escape');
  await expect(viewer).toBeHidden();
  await expect(open).toBeFocused();

  const file = log(ofThu).getByRole('button', { name: /Kế hoạch/ });
  await expect(file).toContainText('Not checked for viruses');
  const [saved] = await Promise.all([ofThu.waitForEvent('download'), file.click()]);
  expect(saved.suggestedFilename()).toMatch(/^Kế hoạch .cuối.\.pdf$/);
  expect(statSync(await saved.path()).size).toBe(500_009);
  // A storage that fails does not take the page, with what is written there.
  await write(ofThu).fill('Not sent yet');
  await ofThu.route(toStorage('uploads'), (route) => route.fulfill({ status: 500, body: 'x' }));
  const answered = ofThu.waitForResponse((answer) => answer.status() === 500);
  await file.click();
  await answered;
  await ofThu.waitForTimeout(500);
  await expect(write(ofThu)).toHaveValue('Not sent yet');
  // Nobody is warned of their own file.
  await expect(log(page).getByRole('button', { name: /Kế hoạch/ })).not.toContainText('viruses');
});

test('several files and a text, chosen, pasted and dropped, arrive in this order', async ({
  page,
  request,
}) => {
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await input(page).setInputFiles([
    document('one.pdf'),
    { name: 'holiday.mp4', mimeType: 'video/mp4', buffer: Buffer.from('x') },
  ]);
  await expect(page.getByRole('alert')).toContainText('Videos cannot be sent.');
  const give = (kind: 'paste' | 'drop', name: string) =>
    write(page).evaluate(
      (element, [type, fileName]) => {
        const data = new DataTransfer();
        data.items.add(new File(['%PDF-1.4'], fileName ?? '', { type: 'application/pdf' }));
        const how = { bubbles: true, cancelable: true };
        element.dispatchEvent(
          type === 'paste'
            ? new ClipboardEvent('paste', { ...how, clipboardData: data })
            : new DragEvent('drop', { ...how, dataTransfer: data }),
        );
      },
      [kind, name],
    );
  await give('paste', 'two.pdf');
  await give('drop', 'three.pdf');
  await expect(write(page)).toHaveAttribute('placeholder', 'Text, sent after the 3 files');
  await write(page).fill('Look at page 2');
  await write(page).press('Enter');
  await expect(log(page).getByText('Delivered').or(log(page).getByText('Sent'))).toBeVisible(LIVE);
  const shown = await log(page).locator('[data-index]').allTextContents();
  expect(shown.map((text) => /one|two|three|Look at page 2/.exec(text)?.[0])).toEqual([
    'one',
    'two',
    'three',
    'Look at page 2',
  ]);
});

test('reloading in the middle of an upload: the file is sent, once', async ({ page, request }) => {
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  let isStuck = true;
  await page.route(toStorage('uploads'), (route) => (isStuck ? never() : route.continue()));
  await input(page).setInputFiles([png('a.png'), document('b.pdf')]);
  await write(page).press('Enter');
  await expect(page.getByRole('progressbar')).toBeVisible();
  await page.waitForTimeout(1_000);
  await expect(log(page).getByText('Sent', { exact: true })).toBeHidden();
  isStuck = false;
  await page.reload();
  // Before the server has it, its copy in this browser is there.
  await expectLoaded(page, 1);
  await expect(log(page).getByText('Sent', { exact: true })).toBeVisible(LIVE);
  await page.reload();
  await expect(log(page).getByText('b.pdf')).toHaveCount(1);
  await expectLoaded(page, 1);
});

test('without a network a file waits; cancelled while it uploads it is gone', async ({
  context,
  page,
  request,
}) => {
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await context.setOffline(true);
  await input(page).setInputFiles(document('later.pdf'));
  await write(page).press('Enter');
  await expect(log(page).getByText('Waiting for the network')).toBeVisible(LIVE);
  await context.setOffline(false);
  await expect(log(page).getByText('Sent', { exact: true })).toBeVisible(LIVE);

  await page.route(toStorage('uploads'), never);
  await input(page).setInputFiles(document('never.pdf'));
  await write(page).press('Enter');
  await page.getByRole('button', { name: 'Cancel' }).click();
  await expect(log(page).getByText('never.pdf')).toHaveCount(0);
  await write(page).fill('Next');
  await write(page).press('Enter');
  await expect(log(page).getByText('Sent', { exact: true })).toBeVisible(LIVE);
});

test('nothing moves when pictures come, at the line of new messages', async ({
  browser,
  page,
  request,
}) => {
  const { anh, thu, say, openAs } = await meet(request);
  const ofThu = await (await browser.newContext()).newPage();
  await openAs(ofThu, thu);
  const show = async (width: number, height: number) => {
    await input(ofThu).setInputFiles(png('x.png', width, height));
    await write(ofThu).press('Enter');
  };
  // Above the line, at it, and below.
  await show(300, 900);
  await show(900, 300);
  await say('Read until here');
  await expect(log(ofThu).getByText('Read until here')).toBeVisible(LIVE);
  await openAs(page, anh);
  await expect(log(ofThu).getByText(/^Seen by/)).toBeVisible(LIVE);
  await page.getByRole('link', { name: 'Write to somebody' }).click();
  await show(400, 800);
  await show(1200, 800);
  await show(64, 48);
  await expect(log(ofThu).getByText(/^(Sent|Delivered)$/)).toBeVisible(LIVE);
  for (let number = 1; number <= 15; number++) await say(`Tin ${String(number)}`);
  await expect(page.getByRole('navigation')).toContainText('18 unread', LIVE);

  // The pictures of the server come when the test says so.
  let asked = 0;
  let release: () => void = () => undefined;
  const isReleased = new Promise<void>((resolve) => {
    release = resolve;
  });
  await page.route(toStorage('media'), async (route) => {
    asked++;
    await isReleased;
    await route.continue();
  });
  await page.reload();
  await page.getByRole('navigation').getByRole('link').first().click();
  const line = log(page).getByText('18 new messages');
  await expect(line).toBeInViewport();
  await page.waitForTimeout(1_000);
  const places = () =>
    log(page).evaluate((list) =>
      [...list.querySelectorAll('[data-index]')].map((row) => {
        const { top, height } = row.getBoundingClientRect();
        return [row.getAttribute('data-index'), Math.round(top), Math.round(height)];
      }),
    );
  expect(asked).toBeGreaterThan(0);
  const before = await places();
  const unread = await page
    .getByRole('navigation')
    .getByText(/unread/)
    .textContent();
  release();
  await expectLoaded(page, 5);
  await page.waitForTimeout(500);
  expect(await places()).toEqual(before);
  expect(
    await page
      .getByRole('navigation')
      .getByText(/unread/)
      .textContent(),
  ).toBe(unread);
  await expect(line).toBeInViewport();
});

test('a GIF stands still among the messages and moves in the viewer, unless nobody wants motion', async ({
  page,
  request,
}) => {
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await input(page).setInputFiles({ name: 'a.gif', mimeType: 'image/gif', buffer: gif() });
  await write(page).press('Enter');
  await expect(log(page).getByText('GIF', { exact: true })).toBeVisible(LIVE);
  await page.reload();
  await expectLoaded(page, 1);
  const open = page.getByRole('button', { name: /^Open the GIF you sent/ });
  expect(await images(page).getAttribute('src')).toContain('thumb');
  const viewer = page.getByRole('dialog', { name: 'Picture' });
  const shown = viewer.getByRole('img');
  await open.click();
  await expect(viewer.getByRole('button', { name: 'Stop the GIF' })).toBeVisible();
  await expect(shown).not.toHaveAttribute('src', /thumb/, LIVE);
  await page.keyboard.press('Escape');

  await page.emulateMedia({ reducedMotion: 'reduce' });
  await open.click();
  await expect(shown).toHaveAttribute('src', /thumb/);
  await viewer.getByRole('button', { name: 'Play the GIF' }).click();
  await expect(shown).not.toHaveAttribute('src', /thumb/, LIVE);
});

test('a profile picture is there for others, and gone after it was removed', async ({
  browser,
  page,
  request,
}) => {
  const { anh, thu, say, openAs } = await meet(request);
  await say('Hi');
  await signIn(page, anh);
  await choose(page, 'Profile picture');
  await page.locator('input[type=file]').setInputFiles(png('me.png'));
  await expect(page.getByRole('button', { name: 'Remove picture' })).toBeVisible(LIVE);
  await expect(page.locator('footer img')).toBeVisible();

  const ofThu = await (await browser.newContext()).newPage();
  await openAs(ofThu, thu);
  const inHeader = ofThu.locator('header img');
  await expect(inHeader).toBeVisible();
  await page.getByRole('button', { name: 'Remove picture' }).click();
  await expect(page.locator('footer img')).toBeHidden();
  await ofThu.reload();
  await expect(log(ofThu).getByText('Hi')).toBeVisible();
  await expect(inHeader).toBeHidden();
});

test('nothing of a file stays in the browser after signing out', async ({ page, request }) => {
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await page.route(toStorage('uploads'), never);
  await input(page).setInputFiles(png('a.png'));
  await write(page).press('Enter');
  await expect(page.getByRole('progressbar')).toBeVisible();
  await signOut(page);
  await expect
    .poll(() =>
      page.evaluate(async () =>
        (await indexedDB.databases()).filter(({ name }) => name?.startsWith('chat-core.data')),
      ),
    )
    .toEqual([]);
});
