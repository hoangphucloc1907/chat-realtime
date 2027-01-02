import { expect, type Locator, type Page } from '@playwright/test';
import { choose, meet, register, settings, signIn, signOut, tokenOf } from './account';
import { comeBack, withPush } from './push';
import { test } from './test';

// STORY-0801: the question, the settings, and that a browser never serves two people (FR-080, FR-082).

const send = async (page: Page, text: string) => {
  await page.getByRole('textbox').fill(text);
  await page.getByRole('textbox').press('Enter');
};
const question = (page: Page) => page.getByRole('region', { name: /^Tell you when/ });
const panel = (page: Page) => page.getByRole('region', { name: 'Notifications' });
const box = (page: Page) => page.getByLabel('Notify me');
const openSettings = (page: Page) => choose(page, 'Notifications');
/** The box shows a choice at once. Only when it takes clicks again is the choice stored, here and at the server. */
const change = async (page: Page, isOn: boolean) => {
  await box(page).click();
  await expect(box(page)).toBeChecked({ checked: isOn });
  await expect(box(page)).not.toHaveAttribute('aria-disabled');
};
const yOf = async (what: Locator) => (await what.boundingBox())?.y;

test('from the first own message it takes two clicks to turn them on, and a third to hide what they say', async ({
  page,
  request,
}) => {
  const browser = await withPush(page, 'wait');
  const { anh, thu, say, openAs } = await meet(request);
  await say('Mai mấy giờ mình đi nhỉ?');
  await openAs(page, anh);
  await expect(page.getByRole('log').getByText('Mai mấy giờ')).toBeVisible();
  await expect(question(page)).toBeHidden();
  expect((await browser.read()).asked).toBe(0);

  await send(page, '7 giờ nhé');
  await expect(
    page.getByRole('region', { name: `Tell you when ${thu.name} answers?` }),
  ).toBeVisible();
  let clicks = 0;
  const click = async (name: string) => {
    clicks++;
    await page.getByRole('button', { name }).click();
  };
  await click('Turn on');
  await expect(page.getByText('Choose “Allow” in the question of your browser')).toBeVisible();
  clicks++; // The one in the question of the browser, which nobody can avoid.
  await browser.answer('granted');
  await expect(page.getByText('Turned on. They show what messages say.')).toBeVisible();
  expect(clicks).toBe(2);
  await expect(page.getByRole('textbox')).toBeFocused();

  await click('Hide that');
  await expect(page.getByText('Turned on, without what messages say.')).toBeVisible();
  expect(clicks).toBe(3);
  await expect(page.getByRole('textbox')).toBeFocused();
  const me = await request.get('/v1/me', { headers: await tokenOf(request, anh) });
  expect(await me.json()).toMatchObject({ push_preview_enabled: false });
});

test('"No thanks" is one click and final, also after a reload and in another conversation', async ({
  page,
  request,
}) => {
  const browser = await withPush(page);
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await send(page, 'Chào');
  await page.getByRole('button', { name: 'No thanks' }).click();
  await expect(page.getByText('You can turn them on in Settings.')).toBeVisible();
  await expect(page.getByRole('textbox')).toBeFocused();
  await page.reload();
  await send(page, 'Chào lần nữa');
  await expect(page.getByText('Chào lần nữa').first()).toBeVisible();
  await page.waitForTimeout(500);
  await expect(question(page)).toBeHidden();
  expect((await browser.read()).asked).toBe(0);
});

test('an answer that comes after "No thanks" changes nothing', async ({ page, request }) => {
  const browser = await withPush(page, 'wait');
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await send(page, 'Chào');
  await page.getByRole('button', { name: 'Turn on' }).click();
  await page.getByRole('button', { name: 'No thanks' }).click();
  await browser.answer('granted');
  await page.waitForTimeout(500);
  expect((await browser.read()).subscription).toBeNull();
  await openSettings(page);
  await expect(box(page)).not.toBeChecked();
});

test('what was answered goes away by itself, but not under the pointer', async ({
  page,
  request,
}) => {
  await withPush(page);
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await send(page, 'Chào');
  await page.getByRole('button', { name: 'Turn on' }).click();
  const said = page.getByText('Turned on. They show what messages say.');
  await said.hover();
  await page.waitForTimeout(9_000);
  await expect(said).toBeVisible();
  await page.mouse.move(700, 300);
  await expect(said).toBeHidden({ timeout: 4_000 });
});

test('a permission that the browser has taken away is noticed, and back with one click', async ({
  page,
  request,
}) => {
  const browser = await withPush(page);
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await send(page, 'Chào');
  await page.getByRole('button', { name: 'Turn on' }).click();
  await expect(page.getByText('Turned on.')).toBeVisible();

  await browser.set({ permission: 'default', subscription: null });
  await page.reload();
  await expect(page.getByText('Your browser turned notifications off')).toBeVisible();
  await page.getByRole('button', { name: 'Turn on again' }).click();
  await expect(page.getByText('Turned on. They show what messages say.')).toBeVisible();
  expect((await browser.read()).subscription).not.toBeNull();
});

test('who blocks them learns how to go on, and allowing them is noticed without a reload', async ({
  page,
  request,
}) => {
  const browser = await withPush(page, 'block');
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await send(page, 'Chào');
  await page.getByRole('button', { name: 'Turn on' }).click();
  await expect(page.getByText('Your browser will block them.')).toBeVisible();
  await openSettings(page);
  await expect(panel(page).getByText('Set Notifications to Allow')).toBeVisible();
  await expect(box(page)).toBeHidden();

  await browser.set({ permission: 'granted' });
  await comeBack(page);
  await expect(box(page)).toBeVisible();
  await box(page).click();
  await expect(box(page)).toBeChecked();
  await expect.poll(async () => (await browser.read()).subscription).not.toBeNull();
});

test('what the browser has lost or the server has changed is repaired without asking', async ({
  page,
  request,
}) => {
  const browser = await withPush(page);
  await signIn(page, await register(request));
  await openSettings(page);
  await change(page, true);
  expect((await browser.read()).subscription).not.toBeNull();
  const first = (await browser.read()).subscription?.endpoint;

  await browser.set({ subscription: null });
  const stored = page.waitForResponse(
    (answer) => answer.url().endsWith('/v1/push/subscriptions') && answer.status() === 201,
  );
  await page.reload();
  await stored;
  const second = (await browser.read()).subscription?.endpoint;
  expect(second).toBeDefined();
  expect(second).not.toBe(first);

  // The server has another key now: the subscription is worth nothing.
  const other = `B${'A'.repeat(86)}`;
  await page.route('**/v1/push/vapid-public-key', (route) =>
    route.fulfill({ json: { public_key: other } }),
  );
  await page.reload();
  await expect.poll(async () => (await browser.read()).subscription?.endpoint).not.toBe(second);
  await expect(box(page)).toBeChecked();
  expect((await browser.read()).asked).toBe(1);
});

test('a browser that somebody signs out of, or that loses its session, serves nobody else', async ({
  page,
  request,
}) => {
  const browser = await withPush(page);
  const [anh, thu] = [await register(request), await register(request)];
  await signIn(page, anh);
  await openSettings(page);
  await change(page, true);
  expect((await browser.read()).subscription).not.toBeNull();
  await signOut(page);
  await expect.poll(async () => (await browser.read()).subscription).toBeNull();

  await signIn(page, thu);
  await openSettings(page);
  await expect(box(page)).toBeVisible();
  await expect(box(page)).not.toBeChecked();
  expect((await browser.read()).subscription).toBeNull();
  await change(page, true);
  expect((await browser.read()).subscription).not.toBeNull();

  // The session ends elsewhere while the page is closed.
  await page.goto('about:blank');
  const headers = await tokenOf(request, thu);
  expect((await request.post('/v1/me/sessions/revoke-others', { headers })).status()).toBe(204);
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible();
  await expect.poll(async () => (await browser.read()).subscription).toBeNull();
  // The same person gets them back, because they did not turn them off.
  await signIn(page, thu);
  await expect.poll(async () => (await browser.read()).subscription).not.toBeNull();
});

test('what is said after turning them on agrees with the settings of the account', async ({
  page,
  request,
}) => {
  await withPush(page);
  const { anh, openAs } = await meet(request);
  // Hidden on another device, long ago.
  const headers = await tokenOf(request, anh);
  const hidden = await request.patch('/v1/me', { headers, data: { push_preview_enabled: false } });
  expect(hidden.status()).toBe(200);
  await openAs(page, anh);
  await send(page, 'Chào');
  await page.getByRole('button', { name: 'Turn on' }).click();
  await expect(page.getByText('Turned on, without what messages say.')).toBeVisible();

  // Shown again in the settings, while the answer can still be read.
  await openSettings(page);
  await page.getByLabel('Show what messages say').click();
  await expect(page.getByLabel('Show what messages say')).toBeChecked();
  await expect(page.getByText('Turned on, without what messages say.')).toBeHidden();
});

test('after a sign-out nothing of the person before is left, not even for themselves', async ({
  page,
  request,
}) => {
  const browser = await withPush(page);
  await page.addInitScript(() => {
    // Those that are on the screen of the system; this Chromium shows none.
    Object.assign(window, { taken: 0 });
    ServiceWorkerRegistration.prototype.getNotifications = () =>
      Promise.resolve([
        { close: () => ((window as unknown as { taken: number }).taken += 1) },
      ] as unknown as Notification[]);
  });
  const { anh, thu, say, openAs } = await meet(request);
  await say('Mai mấy giờ mình đi nhỉ?');
  // Without loading the page again: what it remembers has to go, too.
  const signInHere = async ({ email, password }: typeof anh) => {
    await page.getByLabel('Email').fill(email);
    await page.getByLabel('Password', { exact: true }).fill(password);
    await page.getByRole('button', { name: 'Sign in' }).click();
    await expect(settings(page)).toBeVisible();
  };
  await openAs(page, anh);
  await openSettings(page);
  await change(page, true);
  expect((await browser.read()).subscription).not.toBeNull();
  const taken = () => page.evaluate(() => (window as unknown as { taken: number }).taken);
  const before = await taken();
  await signOut(page);
  await expect.poll(taken).toBeGreaterThan(before);

  await signInHere(anh);
  await openSettings(page);
  await expect(box(page)).toBeVisible();
  await expect(box(page)).not.toBeChecked();
  expect((await browser.read()).subscription).toBeNull();

  await page.getByRole('navigation').getByRole('link').first().click();
  await send(page, 'Chào');
  await expect(question(page)).toBeVisible();
  await signOut(page);
  await signInHere(thu);
  await page.waitForTimeout(500);
  await expect(question(page)).toBeHidden();
});

test('who turns them off is not asked at once, nor after the next message', async ({
  page,
  request,
}) => {
  await withPush(page);
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await send(page, 'Chào');
  await page.getByRole('button', { name: 'Turn on' }).click();
  await expect(page.getByText('Turned on.')).toBeVisible();
  await send(page, 'Chào lần nữa');
  await openSettings(page);
  await change(page, false);
  await page.waitForTimeout(300);
  await expect(question(page)).toBeHidden();
  await page.reload();
  await send(page, 'Lần ba');
  await page.waitForTimeout(500);
  await expect(question(page)).toBeHidden();
});

test('turning them on again that fails says so and can be tried again', async ({
  page,
  request,
}) => {
  const browser = await withPush(page);
  await signIn(page, await register(request));
  await openSettings(page);
  await change(page, true);
  expect((await browser.read()).subscription).not.toBeNull();
  await browser.set({ permission: 'default', subscription: null });
  await page.goto('/');
  await page.route('**/v1/push/subscriptions', (route) => route.abort());
  await page.getByRole('button', { name: 'Turn on again' }).click();
  await expect(page.getByText('Not turned on. Check your connection')).toBeVisible();
  // Nothing half done is left behind.
  expect((await browser.read()).subscription).toBeNull();
  await page.unroute('**/v1/push/subscriptions');
  await page.getByRole('button', { name: 'Turn on again' }).click();
  await expect(page.getByText('Turned on.')).toBeVisible();
});

test('"No thanks" while they are being turned on leaves nothing behind', async ({
  page,
  request,
}) => {
  const browser = await withPush(page);
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await send(page, 'Chào');
  let goOn: () => void = () => undefined;
  const deleted = page.waitForRequest((sent) => sent.method() === 'DELETE');
  await page.route('**/v1/push/subscriptions', async (route) => {
    await new Promise<void>((resolve) => {
      goOn = resolve;
    });
    await route.continue();
  });
  await page.getByRole('button', { name: 'Turn on' }).click();
  await expect.poll(async () => (await browser.read()).subscription).not.toBeNull();
  await page.getByRole('button', { name: 'No thanks' }).click();
  await expect(page.getByText('You can turn them on in Settings.')).toBeVisible();
  goOn();
  await deleted;
  await expect.poll(async () => (await browser.read()).subscription).toBeNull();
});

test('in the settings the focus stays where it is, also with a question that is open', async ({
  page,
  request,
}) => {
  await withPush(page);
  await page.setViewportSize({ width: 1400, height: 800 });
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await send(page, 'Chào');
  await expect(question(page)).toBeVisible();
  await openSettings(page);
  await box(page).focus();
  await page.keyboard.press('Space');
  await expect(box(page)).toBeChecked();
  await expect(question(page)).toBeHidden();
  await page.waitForTimeout(300);
  await expect(box(page)).toBeFocused();
});

test('a choice whose answer is lost shows what the server has stored', async ({
  page,
  request,
}) => {
  await withPush(page);
  await signIn(page, await register(request));
  await openSettings(page);
  const quote = page.getByLabel('Show what messages say');
  await expect(quote).toBeChecked();
  await page.route('**/v1/me', async (route) => {
    if (route.request().method() !== 'PATCH') return route.continue();
    await route.fetch(); // It arrives, and the answer does not.
    return route.abort();
  });
  const lost = page.waitForEvent('requestfailed');
  await quote.click();
  await lost;
  await page.waitForTimeout(500);
  await expect(quote).not.toBeChecked();
  await expect(panel(page).getByText(/^New message from/)).toBeVisible();
  await expect(panel(page).getByText('Not saved.')).toBeHidden();
});

test('a panel that was opened by its address closes, also after it was opened again', async ({
  context,
  page: first,
  request,
}) => {
  await signIn(first, await register(request));
  const page = await context.newPage(); // Nothing is behind its first address.
  await withPush(page);
  await page.goto('/?panel=notifications');
  await expect(panel(page)).toBeVisible();
  await openSettings(page);
  await page.getByRole('button', { name: 'Close' }).click();
  await expect(panel(page)).toBeHidden();
  await expect(page).toHaveURL('/');
  await expect(settings(page)).toBeVisible();
});

test('nothing moves when a box is ticked, while it is stored, and when it fails', async ({
  page,
  request,
}) => {
  await withPush(page);
  await signIn(page, await register(request));
  await openSettings(page);
  const quote = page.getByLabel('Show what messages say');
  await expect(quote).toBeVisible();
  const places = async () => [
    await yOf(box(page)),
    await yOf(quote),
    await yOf(panel(page).getByText('Example')),
  ];
  const before = await places();

  let goOn: () => void = () => undefined;
  const isHeld = new Promise<void>((held) => {
    void page.route('**/v1/push/subscriptions', async (route) => {
      await new Promise<void>((resolve) => {
        goOn = resolve;
        held();
      });
      await route.abort();
    });
  });
  await box(page).click();
  await expect(panel(page).getByText('Turning on…')).toBeVisible();
  expect(await places()).toEqual(before);
  await expect(box(page)).toBeFocused();
  await isHeld;
  goOn();
  await expect(panel(page).getByText('Not turned on. Check your connection')).toBeVisible();
  await expect(box(page)).not.toBeChecked();
  expect(await places()).toEqual(before);

  await quote.click();
  await expect(quote).not.toBeChecked();
  await expect(panel(page).getByText(/^New message from/)).toBeVisible();
  expect(await places()).toEqual(before);
  await page.route('**/v1/me', (route) =>
    route.request().method() === 'PATCH' ? route.abort() : route.continue(),
  );
  await quote.click();
  await expect(panel(page).getByText('Not saved.')).toBeVisible();
  await expect(quote).not.toBeChecked();
  expect(await places()).toEqual(before);
});

test('while nobody knows there is no box and neither "On" nor "Off"', async ({ page, request }) => {
  await withPush(page);
  let isAway = true;
  const waiting: (() => void)[] = [];
  await page.route('**/v1/push/vapid-public-key', async (route) => {
    await new Promise<void>((resolve) => waiting.push(resolve));
    await (isAway ? route.abort() : route.continue());
  });
  await signIn(page, await register(request));
  await settings(page).click();
  const entry = page.getByRole('link', { name: 'Notifications' });
  await expect(entry).toHaveText(/^Notifications\s*$/);
  await entry.click();
  await expect(panel(page).getByText('Reading your settings…').first()).toBeVisible();
  await expect(box(page)).toBeHidden();
  const label = panel(page).getByText('Notify me');
  const before = await yOf(label);
  for (const go of waiting.splice(0)) go();
  await expect(async () => {
    for (const go of waiting.splice(0)) go();
    await expect(panel(page).getByText('Your settings could not be read.')).toBeVisible({
      timeout: 500,
    });
  }).toPass();
  isAway = false;
  await panel(page).getByRole('button', { name: 'Try again' }).click();
  await expect(async () => {
    for (const go of waiting.splice(0)) go();
    await expect(box(page)).toBeVisible({ timeout: 500 });
  }).toPass();
  await expect(box(page)).not.toBeChecked();
  expect(await yOf(label)).toBe(before);
});

test('the panel leaves the conversation as it is: draft, place, and what is unread', async ({
  page,
  request,
}) => {
  await withPush(page);
  await page.setViewportSize({ width: 1400, height: 800 });
  const { anh, say, openAs } = await meet(request);
  await say('Chào');
  await openAs(page, anh);
  const row = page.getByRole('navigation').getByRole('link', { name: /Chào|Tin mới/ });
  await expect(row).not.toContainText('unread');
  const input = page.getByRole('textbox');
  await input.fill('Đang viết dở');
  await openSettings(page);
  await expect(page.getByRole('heading', { level: 2, name: 'Notifications' })).toBeFocused();
  // Beside it from 1,200 px; below that in its place.
  await expect(input).toBeVisible();
  await expect(input).toHaveValue('Đang viết dở');
  await page.setViewportSize({ width: 1000, height: 800 });
  await expect(page.getByRole('heading', { level: 1, name: 'Notifications' })).toBeVisible();
  await expect(input).toBeHidden();
  await expect(page).toHaveTitle(/^Notifications/);

  // What arrives below it is not read.
  await say('Tin mới');
  await expect(row).toContainText('1 unread message');
  await page.waitForTimeout(1_500);
  await expect(row).toContainText('1 unread message');

  await page.goBack();
  await expect(panel(page)).toBeHidden();
  await expect(input).toHaveValue('Đang viết dở');
  await expect(row).not.toContainText('unread');
  await expect(page).not.toHaveTitle(/^Notifications/);

  await openSettings(page);
  await expect(page.getByRole('heading', { level: 1, name: 'Notifications' })).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(panel(page)).toBeHidden();
  await expect(settings(page)).toBeFocused();
  await expect(input).toHaveValue('Đang viết dở');
});

test('every entry of the settings menu can be reached in a low window, also with large text', async ({
  page,
  request,
}) => {
  await withPush(page);
  await page.setViewportSize({ width: 1024, height: 480 });
  await signIn(page, await register(request));
  // It takes the focus when it comes, and then the keyboard would go on from there.
  await expect(page.getByRole('heading', { name: 'Write to somebody first' })).toBeVisible();
  for (const size of ['100%', '200%']) {
    await page.evaluate((to) => {
      document.documentElement.style.fontSize = to;
    }, size);
    await settings(page).click();
    const entries = page.getByRole('group', { name: 'Settings' }).locator('a, button');
    await expect(entries).toHaveCount(7);
    for (const entry of await entries.all()) {
      await page.keyboard.press('Tab');
      await expect(entry).toBeFocused();
      await expect(entry).toBeInViewport({ ratio: 0.99 });
    }
    await page.keyboard.press('Escape');
  }
});

test('in a low window two rows of the list stay in reach above the question', async ({
  page,
  request,
}) => {
  await withPush(page);
  const { anh, openAs } = await meet(request);
  const headers = await tokenOf(request, anh);
  for (const title of ['Một', 'Hai', 'Ba']) {
    await request.post('/v1/conversations/groups', { headers, data: { title, member_ids: [] } });
  }
  await openAs(page, anh);
  await send(page, 'Chào');
  for (const [width, height, size] of [
    [1024, 400, '100%'],
    [1024, 480, '200%'],
  ] as const) {
    await page.setViewportSize({ width, height });
    await page.evaluate((to) => {
      document.documentElement.style.fontSize = to;
    }, size);
    await expect(question(page)).toBeVisible();
    const list = page.getByRole('navigation', { name: 'Conversations' });
    const { rowHeight, listHeight } = await list.evaluate((element) => ({
      rowHeight: element.querySelector('li')?.getBoundingClientRect().height ?? 0,
      listHeight: element.clientHeight,
    }));
    expect(listHeight).toBeGreaterThanOrEqual(Math.min(2 * rowHeight, height / 2) - 1);
    // Both answers and the own name are there as well.
    for (const what of ['No thanks', 'Settings']) {
      const button = page.getByRole('button', { name: what });
      await button.scrollIntoViewIfNeeded();
      await expect(button).toBeInViewport({ ratio: 1 });
    }
  }
});

test('every push shows something, also one that this version cannot read', async ({
  page,
  context,
  browserName,
}) => {
  test.skip(browserName !== 'chromium', 'Asks Chromium');
  await page.goto('/sign-in');
  await page.waitForFunction(() => navigator.serviceWorker.controller !== null);
  // This Chromium has no window and refuses to show any, so the last step is only written down.
  const [worker] = context.serviceWorkers();
  await worker?.evaluate(() => {
    const { registration } = self as unknown as { registration: ServiceWorkerRegistration };
    const seen: unknown[] = [];
    Object.assign(self, { seen });
    registration.showNotification = (title, options) => {
      seen.push([title, options?.body, options?.tag]);
      return Promise.resolve();
    };
  });
  const client = await context.newCDPSession(page);
  const registered = new Promise<string>((resolve) => {
    client.on('ServiceWorker.workerRegistrationUpdated', ({ registrations }) => {
      const [found] = registrations;
      if (found !== undefined) resolve(found.registrationId);
    });
  });
  await client.send('ServiceWorker.enable');
  const registrationId = await registered;
  const deliver = (data: string) =>
    client.send('ServiceWorker.deliverPushMessage', {
      origin: new URL(page.url()).origin,
      registrationId,
      data,
    });
  const shown = () => worker?.evaluate(() => (self as unknown as { seen: unknown[] }).seen.at(-1));

  await deliver(JSON.stringify({ title: 'Minh Thư', body: 'Một', tag: 'a' }));
  await expect.poll(shown).toEqual(['Minh Thư', 'Một', 'a']);
  // Of a newer server, or broken: never silent, and nothing of it is shown.
  for (const unreadable of ['{"what":"ever"}', 'nonsense', '']) {
    await deliver(JSON.stringify({ title: 'Between', body: '', tag: 'b' }));
    await expect.poll(shown).toEqual(['Between', '', 'b']);
    await deliver(unreadable);
    await expect.poll(shown).toEqual(['chat-core', 'You have new messages', 'unknown']);
  }
});
