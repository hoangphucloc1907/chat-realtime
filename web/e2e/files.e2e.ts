import { expect } from '@playwright/test';
import { register, tokenOf } from './account';
import { picture } from './pictures';
import { test } from './test';

// STORY-0702. Everything about the processing itself is tested in the backend. This is about the image that runs it: its
// file system cannot be written to, and it has to contain the decoder with its native library.
test('a profile picture is processed in the real container', async ({ request }) => {
  const headers = await tokenOf(request, await register(request));
  const file = picture(400, 300, [15, 90, 90]);
  const created = await request.post('/v1/attachments', {
    headers,
    data: { name: 'me.png', size_bytes: file.length, mime: 'image/png', purpose: 'avatar' },
  });
  const { attachment, upload } = (await created.json()) as {
    attachment: { id: string };
    upload: { url: string; fields: Record<string, string> };
  };
  const stored = await request.post(upload.url, {
    multipart: { ...upload.fields, file: { name: 'me.png', mimeType: 'image/png', buffer: file } },
  });
  expect(stored.status(), await stored.text()).toBe(204);
  const completed = await request.post(`/v1/attachments/${attachment.id}/complete`, { headers });
  expect(await completed.json()).toMatchObject({ status: 'uploaded', width: 400, height: 300 });

  await expect(async () => {
    const changed = await request.patch('/v1/me', {
      headers: { ...headers, 'Content-Type': 'application/merge-patch+json' },
      data: JSON.stringify({ avatar_attachment_id: attachment.id }),
    });
    expect(await changed.json()).toMatchObject({ avatar_attachment_id: attachment.id });
  }).toPass({ timeout: 15_000 });
});
