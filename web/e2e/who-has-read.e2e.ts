import { expect, type Browser, type Page } from '@playwright/test';
import { openConversation, register, signIn, tokenOf, type Account } from './account';
import { test } from './test';

// STORY-0503: a group of people in browsers of their own, in front of the real servers (FR-061, BR-015, F07).

const log = (page: Page) => page.getByRole('log', { name: 'Messages' });
/** QS-019 is 2 s; the rest is for the machine that runs the tests. Shorter than the 15 s after which a page asks. */
const LIVE = { timeout: 8_000 };

/** The first of the people has written in a group of all of them. */
async function gather(request: Parameters<typeof register>[0], count: number) {
  const people: Account[] = [];
  for (let index = 0; index < count; index++) people.push(await register(request));
  const [me, ...others] = people;
  if (me === undefined) throw new Error('Nobody');
  const headers = await tokenOf(request, me);
  const ids: string[] = [];
  for (const { username } of others) {
    const found = await request.get(`/v1/users/lookup?username=${username}`, { headers });
    ids.push(((await found.json()) as { id: string }).id);
  }
  const created = await request.post('/v1/conversations/groups', {
    headers,
    data: { title: 'Đà Lạt cuối tháng Một', member_ids: ids },
  });
  expect(created.status()).toBe(201);
  const { id } = (await created.json()) as { id: string };
  const say = async (text: string) => {
    const sent = await request.post(`/v1/conversations/${id}/messages`, {
      headers,
      data: { client_msg_id: crypto.randomUUID(), type: 'text', content: [{ type: 'text', text }] },
    });
    expect(sent.status()).toBe(201);
  };
  const remove = async (index: number) => {
    const gone = await request.delete(`/v1/conversations/${id}/members/${ids[index - 1] ?? ''}`, {
      headers,
    });
    expect(gone.status()).toBe(204);
  };
  return { id, people, say, remove };
}

async function openAs(target: Page | Browser, who: Account | undefined, id: string) {
  if (who === undefined) throw new Error('Nobody');
  const page = 'newContext' in target ? await (await target.newContext()).newPage() : target;
  await signIn(page, who);
  await openConversation(page, id);
  await expect(page.getByRole('textbox')).toBeVisible();
  return page;
}

test('who has read so far, the details, and the last reader', async ({
  browser,
  page,
  request,
}) => {
  const { id, people, say, remove } = await gather(request, 3);
  const [me, thu, huy] = people;
  await say('Ai đi Đà Lạt?');
  await openAs(page, me, id);
  const receipt = (name: string | RegExp) => log(page).getByRole('button', { name });
  await expect(receipt('Sent')).toBeVisible();

  const ofThu = await openAs(browser, thu, id);
  const seen = `Seen by ${thu?.name ?? ''}`;
  await expect(receipt(`Sent. ${seen}`)).toBeVisible(LIVE);
  await receipt(/^Sent/).hover();
  await expect(log(page).getByText(seen, { exact: true })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(log(page).getByText(seen, { exact: true })).toBeHidden();

  // With the keyboard: from the composer back to the state, into the details, and back.
  await page.getByRole('button', { name: 'Add a picture or file' }).focus();
  await page.keyboard.press('Shift+Tab');
  await expect(receipt(/^Sent/)).toBeFocused();
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog', { name: 'Message details' });
  await expect(dialog.getByText('Seen · 1')).toBeVisible();
  await expect(dialog.getByRole('listitem')).toHaveText([new RegExp(thu?.name ?? '')]);

  // The last one comes while the details are open.
  const ofHuy = await openAs(browser, huy, id);
  await expect(dialog.getByText('Seen · 2')).toBeVisible(LIVE);
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(receipt('Seen by everyone')).toBeFocused();

  // Any member may ask about any message, and is in the answer.
  await log(ofThu).getByText('Ai đi Đà Lạt?').hover();
  await log(ofThu).getByRole('button', { name: 'Message details' }).click();
  await expect(ofThu.getByRole('dialog').getByText('Seen · 2')).toBeVisible();
  await expect(
    ofThu.getByRole('dialog').getByRole('listitem').filter({ hasText: 'You' }),
  ).toHaveCount(1);
  await ofThu.keyboard.press('Escape');

  // Whoever has to leave sees no state under their last own message, and no details.
  await ofHuy.getByRole('textbox').fill('Mình bận rồi');
  await ofHuy.getByRole('textbox').press('Enter');
  await expect(log(ofHuy).getByRole('button', { name: 'Seen by everyone' })).toBeVisible(LIVE);
  await remove(2);
  await expect(ofHuy.getByText('You are no longer in this group.')).toBeVisible(LIVE);
  await expect(log(ofHuy).getByText('Mình bận rồi')).toBeVisible();
  await expect(log(ofHuy).getByRole('button')).toHaveCount(0);
  await expect(log(ofHuy).getByText(/^(Sent|Delivered|Seen)/)).toHaveCount(0);
});
