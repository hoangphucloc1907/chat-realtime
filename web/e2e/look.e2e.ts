import { expect, type Page } from '@playwright/test';
import { meet, register, settings, signIn, tokenOf } from './account';
import { test } from './test';

// STORY-0605: the parts of the look that can break something (design.md §2 and §3).

const log = (page: Page) => page.getByRole('log', { name: 'Messages' });
const bubble = (page: Page, text: string) => log(page).getByText(text, { exact: true });
const boxOf = async (what: ReturnType<Page['locator']>) => {
  const box = await what.boundingBox();
  if (box === null) throw new Error('Not on screen');
  return { ...box, right: box.x + box.width, bottom: box.y + box.height };
};
/** The names of all animations that have begun, from the first moment of every page on. */
async function watchAnimations(page: Page) {
  await page.addInitScript(() => {
    const seen: string[] = [];
    Object.assign(window, { seen });
    addEventListener('animationstart', ({ animationName }) => seen.push(animationName), true);
  });
  return (name: string) =>
    page.evaluate(
      (wanted) =>
        (window as unknown as { seen: string[] }).seen.filter((each) => each.includes(wanted))
          .length,
      name,
    );
}

test('times have their own column in a wide conversation, and stand above the group in a narrow one', async ({
  page,
  request,
}) => {
  const { anh, say, openAs } = await meet(request);
  await say('Từ bên kia');
  await openAs(page, anh);
  const time = log(page).locator('time').first();
  await expect(time).toBeVisible();
  const [text, wide] = [await boxOf(bubble(page, 'Từ bên kia')), await boxOf(time)];
  expect(wide.x).toBeGreaterThan(text.right);
  expect(wide.y).toBeGreaterThan(text.y);
  expect(wide.bottom).toBeLessThan(text.bottom);

  await page.setViewportSize({ width: 390, height: 780 });
  await expect(async () => {
    const [above, below] = [await boxOf(time), await boxOf(bubble(page, 'Từ bên kia'))];
    expect(above.bottom).toBeLessThanOrEqual(below.y);
  }).toPass();
});

test('a message that arrives rises without making the list longer; loaded history does not', async ({
  page,
  request,
}) => {
  const { anh, say, openAs } = await meet(request);
  for (let number = 1; number <= 20; number++) await say(`Tin ${String(number)}`);
  const count = await watchAnimations(page);
  await openAs(page, anh);
  await page.getByRole('button', { name: /new messages?$/ }).click();
  await expect(bubble(page, 'Tin 20')).toBeInViewport();
  await page.waitForTimeout(500);
  expect(await count('rise')).toBe(0);

  const lengths = page.evaluate(async () => {
    const list = document.querySelector('[role="log"]');
    const seen: number[] = [];
    for (const start = performance.now(); performance.now() - start < 2_500;) {
      await new Promise(requestAnimationFrame);
      const length = list?.scrollHeight ?? 0;
      if (seen.at(-1) !== length) seen.push(length);
    }
    return seen;
  });
  await say('Vừa tới');
  await expect(bubble(page, 'Vừa tới')).toBeInViewport();
  const seen = await lengths;
  // Never longer than at rest: the room for the rise is inside the list.
  expect(Math.max(...seen)).toBe(seen.at(-1));
  expect(await count('rise')).toBe(1);

  // An own one rises once, also when the server has answered and the row is drawn again.
  await page.getByRole('textbox').fill('Của mình');
  await page.getByRole('textbox').press('Enter');
  await expect(log(page).getByText(/^(Sent|Delivered)$/)).toBeVisible();
  await page.waitForTimeout(300);
  expect(await count('rise')).toBe(2);
});

test('nothing moves for somebody who does not want it', async ({ page, request }) => {
  const { anh, say, openAs } = await meet(request);
  await say('Đầu tiên');
  const count = await watchAnimations(page);
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await openAs(page, anh);
  // Or both would come together, as history that never rises.
  await expect(bubble(page, 'Đầu tiên')).toBeVisible();
  await say('Vừa tới');
  await expect(bubble(page, 'Vừa tới')).toBeInViewport();
  await page.waitForTimeout(300);
  expect(await count('')).toBe(0);

  // Nor later, when effects are allowed again: nothing of what came meanwhile rises then.
  await page.emulateMedia({ reducedMotion: 'no-preference' });
  await page.waitForTimeout(300);
  expect(await count('rise')).toBe(0);
});

test('the settings menu is whole in a low window, and closes in every way', async ({
  page,
  request,
}) => {
  await page.setViewportSize({ width: 1024, height: 480 });
  await signIn(page, await register(request));
  const menu = page.getByRole('group', { name: 'Settings' });
  await settings(page).click();
  await expect(menu.getByText('Online status')).toBeInViewport({ ratio: 1 });
  await expect(menu.getByText('Sign out')).toBeInViewport({ ratio: 1 });
  // Nothing lies over it.
  await menu.getByText('Theme').click();
  await expect(menu.getByText('Dark')).toBeVisible();

  await page.keyboard.press('Escape');
  await expect(menu).toBeHidden();
  await expect(settings(page)).toBeFocused();
  await settings(page).press('Enter');
  await page.mouse.click(900, 460);
  await expect(menu).toBeHidden();
  await expect(settings(page)).toBeFocused();
  // A click on something else only closes it.
  await settings(page).press('Enter');
  const { x, y } = await boxOf(page.getByRole('link', { name: 'Write to somebody' }));
  await page.mouse.click(x + 20, y + 20);
  await expect(menu).toBeHidden();
  await expect(page).toHaveURL('/');
  // The keyboard goes through it, and beyond it closes.
  await settings(page).press('Enter');
  await settings(page).press('Shift+Tab');
  await expect(menu).toBeHidden();
  await expect(settings(page)).not.toBeFocused();
});

test('the selection glides to the next row, and another conversation fades in', async ({
  page,
  request,
}) => {
  const { anh, say, openAs } = await meet(request);
  await say('Chào');
  const headers = await tokenOf(request, anh);
  const data = { title: 'Đà Lạt', member_ids: [] };
  expect((await request.post('/v1/conversations/groups', { headers, data })).status()).toBe(201);
  const count = await watchAnimations(page);
  await openAs(page, anh);
  await expect(bubble(page, 'Chào')).toBeVisible();
  // Nothing was open before, so there is nowhere to glide from.
  expect(await count('glide')).toBe(0);
  await expect.poll(() => count('fade')).toBeGreaterThan(0);
  const fades = await count('fade');
  await page.getByRole('navigation').getByRole('link', { name: 'Đà Lạt' }).click();
  await expect.poll(() => count('glide')).toBe(1);
  await expect.poll(() => count('fade')).toBeGreaterThan(fades);
});

test('a line only where something is hidden: under the header, and at the end of the list', async ({
  page,
  request,
}) => {
  const { anh, say, openAs } = await meet(request);
  await say('Chào');
  await openAs(page, anh);
  const frame = log(page).locator('..');
  const list = page.getByRole('navigation', { name: 'Conversations' });
  await expect(bubble(page, 'Chào')).toBeVisible();
  await expect(frame).not.toHaveAttribute('data-scrolled');
  await expect(list).not.toHaveAttribute('data-goes-on');

  for (let number = 1; number <= 30; number++) await say(`Tin ${String(number)}`);
  await expect(bubble(page, 'Tin 30')).toBeInViewport();
  await expect(frame).toHaveAttribute('data-scrolled');
  await log(page).evaluate((element) => {
    element.scrollTop = 0;
  });
  await expect(frame).not.toHaveAttribute('data-scrolled');

  // So low that the only row does not fit into its half of the window.
  await page.setViewportSize({ width: 1024, height: 100 });
  expect(
    await list.evaluate((element) => element.scrollHeight - element.clientHeight),
  ).toBeGreaterThan(1);
  await expect(list).toHaveAttribute('data-goes-on');
  await list.evaluate((element) => {
    element.scrollTop = element.scrollHeight;
  });
  await expect(list).not.toHaveAttribute('data-goes-on');
});
