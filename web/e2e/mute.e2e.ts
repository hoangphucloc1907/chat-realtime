import { expect, type APIRequestContext, type Page } from '@playwright/test';
import { meet, openConversation, register, tokenOf, type Account } from './account';
import { test } from './test';

// STORY-0212: muting a conversation, and its details as a panel or a page (FR-028).

const HOUR = 60 * 60_000;
/** Shorter than the 15 s after which a page asks. */
const LIVE = { timeout: 8_000 };
const wide = { width: 1400, height: 800 };

const details = (page: Page) =>
  page.getByRole('region', { name: /^(Conversation|Group) details$/ });
const toDetails = (page: Page) =>
  page.getByRole('link', { name: /^(Conversation|Group) details: / });
const button = (page: Page, name: string) => details(page).getByRole('button', { name });
const row = (page: Page) => page.getByRole('navigation').getByRole('link').first();
const write = async (page: Page, text: string) => {
  await page.getByRole('textbox').fill(text);
  await page.getByRole('textbox').press('Enter');
};
const mute = async (page: Page, time = '1 hour') => {
  await toDetails(page).click();
  await button(page, 'Mute').click();
  await button(page, time).click();
  await expect(button(page, 'Turn notifications on again')).toBeVisible();
};
const mutedUntil = async (request: APIRequestContext, who: Account) => {
  const inbox = await request.get('/v1/sync/inbox', { headers: await tokenOf(request, who) });
  const { items } = (await inbox.json()) as { items: { me: { muted_until: string | null } }[] };
  return items[0]?.me.muted_until ?? null;
};

test('a group is muted in three clicks; it still arrives and counts, and only my devices learn of it', async ({
  browser,
  page,
  request,
}) => {
  const [anh, thu] = [await register(request), await register(request)];
  const [token, tokenOfThu] = [await tokenOf(request, anh), await tokenOf(request, thu)];
  const found = await request.get(`/v1/users/lookup?username=${anh.username}`, {
    headers: tokenOfThu,
  });
  const { id: anhId } = (await found.json()) as { id: string };
  const created = await request.post('/v1/conversations/groups', {
    headers: { ...tokenOfThu, 'Idempotency-Key': crypto.randomUUID() },
    data: { title: 'Đà Lạt cuối tuần', member_ids: [anhId] },
  });
  const { id } = (await created.json()) as { id: string };
  const open = async (target: Page, who: Account, path: string) => {
    await target.setViewportSize(wide);
    await target.goto('/');
    await target.getByLabel('Email').fill(who.email);
    await target.getByLabel('Password', { exact: true }).fill(who.password);
    await target.getByRole('button', { name: 'Sign in' }).click();
    await expect(row(target)).toBeVisible();
    await target.goto(path);
  };
  const phone = await (await browser.newContext()).newPage();
  const ofThu = await (await browser.newContext()).newPage();
  await open(page, anh, `/c/${id}`);
  await open(phone, anh, '/new');
  await open(ofThu, thu, `/c/${id}`);
  await expect(row(phone)).toContainText('Đà Lạt cuối tuần');

  let clicks = 0;
  const count = async (click: Promise<void>) => {
    clicks++;
    await click;
  };
  await count(toDetails(page).click());
  await count(button(page, 'Mute').click());
  await count(button(page, 'Until I turn them on').click());
  await expect(details(page).getByText('Off until you turn them on')).toBeVisible();
  expect(clicks).toBe(3);
  await expect(button(page, 'Turn notifications on again')).toBeFocused();
  await expect(row(page)).toContainText('Muted');
  await expect(row(phone)).toContainText('Muted', LIVE);

  await page.goto('/new'); // Or it would be read there.
  await write(ofThu, 'Mình đặt phòng rồi nhé');
  await expect(row(phone)).toContainText('Mình đặt phòng rồi nhé', LIVE);
  await expect(row(phone)).toContainText('unread message');
  await expect(row(phone)).toContainText('Muted');
  await expect(row(ofThu)).not.toContainText('Muted');
  expect(await mutedUntil(request, thu)).toBeNull();
  expect(await mutedUntil(request, anh)).toBe('infinity');

  await row(page).click();
  await toDetails(page).click();
  await button(page, 'Turn notifications on again').click();
  await expect(button(page, 'Mute')).toBeVisible();
  await expect(row(phone)).not.toContainText('Muted', LIVE);
  await request.patch(`/v1/conversations/${id}/me`, {
    headers: token,
    data: { muted_for_seconds: 3600 },
  });
  await expect(button(page, 'Turn notifications on again')).toBeVisible(LIVE);
});

for (const wrong of [-5, 5]) {
  test(`an hour is an hour, also by a clock that is wrong by ${String(wrong)} hours, and it ends by itself`, async ({
    page,
    request,
  }) => {
    const { anh, say, openAs } = await meet(request);
    await say('Chào');
    await page.clock.install({ time: Date.now() + wrong * HOUR });
    await page.setViewportSize(wide);
    await openAs(page, anh);
    const before = Date.now();
    await mute(page);
    const until = Date.parse((await mutedUntil(request, anh)) ?? '');
    expect(until - before).toBeGreaterThan(HOUR - 10_000);
    expect(until - before).toBeLessThan(HOUR + 30_000);

    // From here on the page jumps ahead. The server would not, and the next answer of the list would take the jump back.
    await page.route('**/v1/sync/inbox*', async (route) => {
      const response = await route.fetch();
      const now = (await page.evaluate(() => Date.now())) - wrong * HOUR;
      const body = (await response.json()) as object;
      await route.fulfill({
        response,
        json: { ...body, server_time: new Date(now).toISOString() },
      });
    });

    await page.clock.fastForward(HOUR - 120_000);
    await expect(row(page)).toContainText('Muted');
    await page.clock.fastForward(180_000);
    await expect(row(page)).not.toContainText('Muted');
    await expect(button(page, 'Mute')).toBeVisible();
    await page.unrouteAll({ behavior: 'ignoreErrors' });
  });
}

test('what is being written and chosen stays when the details open, close, and the window changes', async ({
  page,
  request,
}) => {
  const { id, anh, thu, openAs } = await meet(request);
  await page.setViewportSize(wide);
  await openAs(page, anh);
  const draft = page.getByRole('textbox', { includeHidden: true });
  await draft.fill('Chưa gửi');
  await toDetails(page).click();
  await expect(details(page).getByRole('heading', { level: 2 })).toHaveText('Conversation details');
  await expect(details(page).getByRole('heading', { level: 3 })).toHaveText(thu.name);
  await expect(draft).toBeVisible();
  await button(page, 'Mute').click();

  await page.setViewportSize({ width: 1000, height: 800 });
  await expect(draft).toBeHidden();
  await expect(details(page).getByRole('heading', { level: 1 })).toHaveText('Conversation details');
  await expect(details(page).getByRole('heading', { level: 2 })).toHaveText(thu.name);
  await expect(button(page, '8 hours')).toBeVisible();
  await page.setViewportSize({ width: 390, height: 780 });
  await expect(button(page, '8 hours')).toBeVisible();
  await page.goBack();
  await expect(draft).toBeVisible();
  await expect(draft).toHaveValue('Chưa gửi');
  await expect(page).toHaveURL(`/c/${id}`);
  await toDetails(page).press('Enter');
  await expect(details(page).getByRole('heading', { level: 1 })).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(draft).toHaveValue('Chưa gửi');
  await expect(toDetails(page)).toBeFocused();
});

test('a change that fails says so and changes nothing, and one whose answer is lost is shown', async ({
  page,
  request,
}) => {
  const { anh, say, openAs } = await meet(request);
  await say('Chào');
  await page.setViewportSize(wide);
  await openAs(page, anh);
  await toDetails(page).click();
  await button(page, 'Mute').click();
  await page.route('**/v1/conversations/*/me', (route) => route.abort());
  await button(page, '1 week').click();
  const failed = details(page).getByText('Not saved. Check your connection and try again.');
  await expect(failed).toBeVisible();
  await expect(button(page, '1 week')).toBeFocused();
  await expect(row(page)).not.toContainText('Muted');

  await page.unroute('**/v1/conversations/*/me');
  await page.route('**/v1/conversations/*/me', async (route) => {
    await route.fetch();
    await route.abort();
  });
  const isLost = page.waitForEvent('requestfailed', (each) => each.url().endsWith('/me'));
  await button(page, '1 week').click();
  await expect(button(page, 'Turn notifications on again')).toBeVisible(LIVE);
  // The other devices may be told before the answer is lost, and only then it could be shown as failed.
  await isLost;
  await page.waitForTimeout(300);
  await expect(failed).toBeHidden();
});

test('details that were asked for by their address: not of a conversation that is not there', async ({
  page,
  request,
}) => {
  const { id, anh, say, openAs } = await meet(request);
  await say('Chào');
  await page.setViewportSize({ width: 390, height: 780 });
  await openAs(page, anh);
  await openConversation(page, id, '?panel=mute');
  await expect(button(page, '1 hour')).toBeVisible();
  await page.goto(`/c/${crypto.randomUUID()}?panel=details`);
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  await expect(details(page)).toBeHidden();
  await expect(page.getByRole('link', { name: 'Back' }).first()).toBeVisible();
  await page.goto('/?panel=details');
  await expect(row(page)).toBeVisible();
  await expect(details(page)).toBeHidden();
});

test('the answer takes the focus from nobody who writes meanwhile, and a refusal says what it is', async ({
  page,
  request,
}) => {
  const { anh, openAs } = await meet(request);
  await page.setViewportSize(wide);
  await openAs(page, anh);
  await toDetails(page).click();
  await button(page, 'Mute').click();
  let goOn: () => void = () => undefined;
  const isHeld = new Promise<void>((held) => {
    void page.route('**/v1/conversations/*/me', async (route) => {
      await new Promise<void>((resolve) => {
        goOn = resolve;
        held();
      });
      await route.continue();
    });
  });
  await button(page, '8 hours').click();
  await page.getByRole('textbox').click();
  await isHeld;
  goOn();
  await expect(button(page, 'Turn notifications on again')).toBeVisible();
  await page.waitForTimeout(300);
  await expect(page.getByRole('textbox')).toBeFocused();

  // The flag is off.
  await page.unroute('**/v1/conversations/*/me');
  await page.route('**/v1/conversations/*/me', (route) =>
    route.fulfill({ status: 404, json: { code: 'not_found', status: 404 } }),
  );
  await button(page, 'Turn notifications on again').click();
  await expect(details(page).getByText('This cannot be changed at the moment.')).toBeVisible();
});

test('what happened in the details of one conversation is not shown in those of another', async ({
  page,
  request,
}) => {
  const [first, second] = [await meet(request), await register(request)];
  const headers = await tokenOf(request, first.anh);
  const found = await request.get(`/v1/users/lookup?username=${second.username}`, { headers });
  const { id: personId } = (await found.json()) as { id: string };
  const opened = await request.post('/v1/conversations/direct', {
    headers,
    data: { user_id: personId },
  });
  const { id } = (await opened.json()) as { id: string };
  await page.setViewportSize(wide);
  await first.openAs(page, first.anh);
  await openConversation(page, id, '?panel=details');
  await expect(button(page, 'Mute')).toBeVisible();
  // As with the menu of the history, without anything in between.
  const go = (to: string) =>
    page.evaluate((path) => {
      history.pushState(null, '', path);
      dispatchEvent(new PopStateEvent('popstate', { state: null }));
    }, to);
  await page.route('**/v1/conversations/*/me', (route) => route.abort());
  await button(page, 'Mute').click();
  await button(page, '1 week').click();
  await expect(details(page).getByText('Not saved.')).toBeVisible();
  await go(`/c/${first.id}?panel=details`);
  await expect(details(page).getByRole('heading', { level: 3 })).toHaveText(first.thu.name);
  await expect(details(page).getByText('Not saved.')).toBeHidden();
  await expect(button(page, '1 week')).toBeHidden();
});
