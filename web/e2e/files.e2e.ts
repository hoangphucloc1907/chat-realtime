import { crc32, deflateSync } from 'node:zlib';
import { expect, test } from '@playwright/test';
import { register, tokenOf } from './account';

/** A PNG of one colour, as a program writes it. */
export function picture(width: number, height: number, color: [number, number, number]) {
  const chunk = (type: string, data: Buffer) => {
    const content = Buffer.concat([Buffer.from(type), data]);
    const [length, sum] = [Buffer.alloc(4), Buffer.alloc(4)];
    length.writeUInt32BE(data.length);
    sum.writeUInt32BE(crc32(content));
    return Buffer.concat([length, content, sum]);
  };
  const head = Buffer.alloc(13);
  head.writeUInt32BE(width);
  head.writeUInt32BE(height, 4);
  head.set([8, 2], 8);
  const row = Buffer.concat([Buffer.from([0]), Buffer.alloc(width * 3, Buffer.from(color))]);
  const rows = Buffer.concat(Array.from({ length: height }, () => row));
  return Buffer.concat([
    Buffer.from('89504e470d0a1a0a', 'hex'),
    chunk('IHDR', head),
    chunk('IDAT', deflateSync(rows)),
    chunk('IEND', Buffer.alloc(0)),
  ]);
}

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
