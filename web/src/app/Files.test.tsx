import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, test, vi } from 'vitest';
import type { FileInfo } from '../api/files';
import {
  direct,
  group,
  id,
  INBOX,
  list,
  message,
  NOW,
  open,
  page,
  pass,
  startAsChatUser,
} from '../test/chat';
import type { Message } from '../test/chat';
import { fieldProblem, ME, problem, type serve } from '../test/server';
import { file, FakeUpload, startStorage } from '../test/storage';

// Pictures and files on screen (STORY-0704, design.md §3). Their way through the queue: sync/files.test.ts; with the real
// storage and a real browser: e2e/attachments.e2e.ts.

startAsChatUser();

type Routes = Parameters<typeof serve>[0];
const CREATE = 'POST /v1/attachments';
const LINKS = 'POST /v1/attachments/links';
const SEND = `POST /v1/conversations/${id(1)}/messages`;
const FILE = id(700);
const picture: FileInfo = {
  id: FILE,
  status: 'ready',
  name: 'IMG_2041.jpg',
  mime: 'image/jpeg',
  size_bytes: 300_000,
  width: 3000,
  height: 2000,
  scan_status: 'not_scanned',
  has_thumbnail: true,
};
const document: FileInfo = {
  id: FILE,
  status: 'ready',
  name: 'Plan.pdf',
  mime: 'application/pdf',
  size_bytes: 2_516_582,
  width: null,
  height: null,
  scan_status: 'not_scanned',
  has_thumbnail: false,
};
const withFile = (info: FileInfo, caption = '', more: Partial<Message> = {}) =>
  message('', {
    type: info.mime?.startsWith('image/') ? 'media' : 'file',
    content: [
      { type: 'attachment', attachment_id: info.id },
      ...(caption === '' ? [] : [{ type: 'text' as const, text: caption }]),
    ],
    fallback: `[File] ${info.name ?? ''}`,
    attachments: [info],
    ...more,
  });
const linked = () => (_: Request, body: unknown) => {
  const { items } = body as { items: { attachment_id: string; variant: string }[] };
  return Response.json({
    items: items.map(({ attachment_id, variant }) => ({
      attachment: { id: attachment_id, status: 'ready' },
      variant,
      url: `http://files/${attachment_id}/${variant}`,
      expires_at: new Date(Date.now() + 300_000).toISOString(),
    })),
  });
};

function start(messages: Message[], routes: Routes = {}) {
  startStorage();
  return open(`/c/${id(1)}`, {
    [INBOX]: () => page([direct(1, 'Minh Thư', messages.at(-1))]),
    [`GET /v1/conversations/${id(1)}/messages`]: () =>
      Response.json({ items: messages, has_more_before: false, has_more_after: false }),
    [LINKS]: linked(),
    ...routes,
  });
}
const log = () => screen.findByRole('log');
const picker = () =>
  waitFor(() => {
    const input = window.document.querySelector<HTMLInputElement>('form input[type=file]');
    if (input === null) throw new Error('There is no input for files');
    return input;
  });
async function choose(...files: File[]) {
  const input = await picker();
  await act(async () => {
    fireEvent.change(input, { target: { files } });
    await Promise.resolve();
  });
}
const send = () => screen.getByRole('button', { name: 'Send' });
const chosen = () => screen.queryByRole('list', { name: 'Chosen files' });

describe('messages with files', () => {
  test('a picture is as large as it will be before it is there, and its name is nobody’s business', async () => {
    const links = linked();
    let isReady = false;
    await start([withFile(picture, 'This morning')], {
      [LINKS]: (request, body) => (isReady ? links(request, body) : problem(503, { code: 'x' })),
    });
    const button = await screen.findByRole('button', {
      name: 'Open the picture Minh Thư sent at 10:30',
    });
    const frame = () => button.parentElement?.getAttribute('style');
    const before = frame();
    expect(before).toContain('--width: 360px');
    expect(before).toContain('--ratio: 360 / 240');
    expect(button.querySelector('img')).toBeNull();
    isReady = true;
    await pass(5_000);
    expect(button.querySelector('img')?.getAttribute('src')).toBe(`http://files/${FILE}/thumbnail`);
    expect(frame()).toBe(before);
    expect((await log()).textContent).toContain('This morning');
    expect((await log()).textContent).not.toContain('IMG_2041');
  });

  test('one that is being processed says so, in the same size', async () => {
    await start([withFile({ ...picture, status: 'uploaded', has_thumbnail: false })]);
    const waiting = await screen.findByRole('img', { name: 'The picture is being processed' });
    expect(waiting.parentElement?.getAttribute('style')).toContain('--ratio: 360 / 240');
  });

  test.each(['deleted', 'rejected'] as const)(
    'one that is %s is not there any more',
    async (status) => {
      await start([withFile({ id: FILE, status }, 'Look')]);
      const shown = await log();
      await within(shown).findByText('This file is no longer available');
      expect(within(shown).getByText('Look')).not.toBeNull();
      expect(within(shown).queryByRole('button', { name: /Open|Download/ })).toBeNull();
      expect(list().textContent).toContain('This file is no longer available');
    },
  );

  test('a file says what it is; only those of others are not checked for viruses', async () => {
    const mine = { sender_id: ME, seq: 2, id: id(901) };
    await start([withFile(document), withFile({ ...document, id: id(701) }, '', mine)]);
    const [theirs, own] = await within(await log()).findAllByRole('button', { name: /Plan\.pdf/ });
    expect(theirs?.textContent).toBe('Download Plan.pdf PDF · 2.4 MB · Not checked for viruses');
    expect(own?.textContent).toBe('Download Plan.pdf PDF · 2.4 MB');
    expect(list().textContent).toContain('You: Plan.pdf');
  });

  test('a file that cannot be saved says why', async () => {
    const { user } = await start([withFile(document)], {
      [LINKS]: () => Response.json({ items: [] }),
    });
    await user.click(await screen.findByRole('button', { name: /Plan\.pdf/ }));
    await screen.findByText('Not downloaded. This file is no longer available.');
  });

  test('all pictures on screen ask for their links in one request', async () => {
    const messages = [1, 2, 3, 4, 5].map((seq) =>
      withFile({ ...picture, id: id(700 + seq) }, '', { seq, id: id(900 + seq) }),
    );
    const { sent } = await start(messages);
    await waitFor(async () => {
      expect((await log()).querySelectorAll('img')).toHaveLength(5);
    });
    expect(sent.filter(({ route }) => route === LINKS)).toHaveLength(1);
  });

  test('a picture whose link has expired asks for another one, and then lets the user try', async () => {
    const { sent, user } = await start([withFile(picture)]);
    const count = () => sent.filter(({ route }) => route === LINKS).length;
    const shown = () =>
      waitFor(async () => {
        const image = (await log()).querySelector('img');
        if (image === null) throw new Error('No picture');
        return image;
      });
    fireEvent.error(await shown());
    await waitFor(() => {
      expect(count()).toBe(2);
    });
    fireEvent.error(await shown());
    await user.click(
      await screen.findByRole('button', { name: 'The picture did not load. Try again' }),
    );
    await shown();
    expect(count()).toBe(3);
  });
});

describe('links and people', () => {
  test('pictures on screen stay as they are when another one comes after their links have expired', async () => {
    const messages = [withFile(picture)];
    const { sent } = await start(messages, {});
    const asked = () =>
      sent
        .filter(({ route }) => route === LINKS)
        .map(({ body }) => (body as { items: { attachment_id: string }[] }).items)
        .map((items) => items.map(({ attachment_id }) => attachment_id));
    await waitFor(() => {
      expect(asked()).toEqual([[FILE]]);
    });
    const first = (await log()).querySelector('img');
    await pass(300_000);
    messages.push(withFile({ ...picture, id: id(701) }, '', { seq: 2, id: id(901) }));
    await pass(20_000);
    await waitFor(async () => {
      expect((await log()).querySelectorAll('img')).toHaveLength(2);
    });
    expect(asked()).toEqual([[FILE], [id(701)]]);
    expect((await log()).querySelector('img')).toBe(first);
  });

  test('somebody in a group with another picture than before: the members are read again', async () => {
    const [before, now] = [id(720), id(721)];
    let current = before;
    const last = withFile(document, '', { sender_id: id(510) });
    const members = `GET /v1/conversations/${id(1)}/members`;
    const links = linked();
    const { sent } = await start([last], {
      [INBOX]: () => page([group(1, 'Nhà', last)]),
      [members]: () =>
        Response.json({
          items: [
            {
              user: {
                id: id(510),
                kind: 'user',
                username: 'huy',
                display_name: 'Quốc Huy',
                avatar_attachment_id: current,
              },
              role: 'member',
              joined_at: NOW.toISOString(),
            },
          ],
        }),
      [LINKS]: (request, body) => {
        const { items } = body as { items: { attachment_id: string }[] };
        // By now the person has another one, and the server shows nobody the earlier one.
        if (items.some((item) => item.attachment_id === before)) current = now;
        return links(request, {
          items: items.filter((item) => item.attachment_id !== before),
        });
      },
    });
    await waitFor(async () => {
      expect((await log()).querySelector('img')?.getAttribute('src')).toContain(now);
    });
    expect(sent.filter(({ route }) => route === members)).toHaveLength(2);
  });
});

describe('choosing files', () => {
  test('a text that is written at once does not overtake a large picture', async () => {
    let look: (picture: null) => void = () => undefined;
    vi.stubGlobal(
      'createImageBitmap',
      () =>
        new Promise((resolve) => {
          look = resolve;
        }),
    );
    const { user } = await start([message('Hi')], { [CREATE]: () => problem(503, { code: 'x' }) });
    await choose(file('IMG_1.jpg', 'image/jpeg'));
    await user.click(send());
    await user.type(screen.getByRole('textbox'), 'Look at this{Enter}');
    await within(await log()).findByText('Look at this');
    const rows = [...(await log()).querySelectorAll('[data-index]')];
    expect(rows).toHaveLength(3);
    expect(rows[1]?.querySelector('[aria-label="Picture that is being sent"]')).not.toBeNull();
    look(null);
  });

  test.each([
    ['from a file manager, which adds the name', ['Files', 'text/plain'], true],
    ['from a page, which adds its source', ['Files', 'text/html'], true],
    [
      'of text from an office program, which adds a picture',
      ['Files', 'text/plain', 'text/html'],
      false,
    ],
  ])('pasting %s', async (_, types, isTaken) => {
    await start([message('Hi')]);
    await picker();
    fireEvent.paste(screen.getByRole('textbox'), {
      clipboardData: { files: [file('Plan.pdf', 'application/pdf')], types },
    });
    expect(chosen() !== null).toBe(isTaken);
  });

  test('one file takes the text as its caption, and can be taken out again', async () => {
    const { user } = await start([message('Hi')]);
    await choose(file('Plan.pdf', 'application/pdf'));
    const box = screen.getByRole('textbox', { name: 'Text' });
    expect(box.getAttribute('placeholder')).toBe('Add a caption');
    await user.click(screen.getByRole('button', { name: 'Take out Plan.pdf' }));
    expect(chosen()).toBeNull();
    expect(screen.getByRole('textbox').getAttribute('placeholder')).toBe('Write to Minh Thư');
  });

  test('what cannot be sent says why at once, and the others can be sent', async () => {
    const bodies: unknown[] = [];
    let number = 0;
    const { user } = await start([message('Hi')], {
      [CREATE]: (_, body) => {
        bodies.push(body);
        return Response.json(
          {
            attachment: { id: id(710 + number++), status: 'pending' },
            upload: { url: 'http://files/uploads', fields: {}, expires_at: '' },
          },
          { status: 201 },
        );
      },
    });
    const large = file('film.zip', 'application/zip');
    Object.defineProperty(large, 'size', { value: 26 * 1024 * 1024 });
    await choose(
      file('a.pdf', 'application/pdf'),
      file('b.csv', 'application/vnd.ms-excel'),
      file('run.exe', 'application/x-msdownload'),
      file('trip.mp4', 'video/mp4'),
      file('none.txt', 'text/plain', ''),
      large,
    );
    const said = screen.getByRole('alert').textContent;
    for (const reason of ['this type', 'Videos', 'is empty', '25 MB'])
      expect(said).toContain(reason);
    expect(within(chosen() ?? window.document.body).getAllByText('Will not be sent')).toHaveLength(
      4,
    );
    expect(screen.getByRole('textbox').getAttribute('placeholder')).toBe(
      'Text, sent after the 2 files',
    );
    FakeUpload.answer = null;
    await user.click(send());
    expect(chosen()).toBeNull();
    await waitFor(() => {
      expect(FakeUpload.all).toHaveLength(1);
    });
    expect(bodies).toEqual([
      { name: 'a.pdf', mime: 'application/pdf', size_bytes: 1, purpose: 'message' },
    ]);
    await within(await log()).findByText('b.csv');
  });

  test('chosen files stay in their conversation', async () => {
    const { user } = await start([message('Hi')]);
    await choose(file('Plan.pdf', 'application/pdf'));
    await user.click(screen.getByRole('link', { name: 'Write to somebody' }));
    await user.click(within(list()).getByRole('link', { name: /Minh Thư/ }));
    await screen.findByText('Plan.pdf');
  });

  test('when the browser cannot store them, they come back', async () => {
    const { user } = await start([message('Hi')]);
    await choose(file('Plan.pdf', 'application/pdf'));
    await user.type(screen.getByRole('textbox'), 'Page 2');
    const add = vi.spyOn(IDBObjectStore.prototype, 'add').mockImplementation(() => {
      throw new DOMException('Full', 'QuotaExceededError');
    });
    await user.click(send());
    await screen.findByText(/Your browser did not store the message/);
    add.mockRestore();
    expect(chosen()?.textContent).toContain('Plan.pdf');
    expect(screen.getByRole<HTMLTextAreaElement>('textbox').value).toBe('Page 2');
  });
});

describe('a file on its way', () => {
  const created = () =>
    Response.json(
      {
        attachment: { id: FILE, status: 'pending' },
        upload: { url: 'http://files/uploads', fields: {}, expires_at: '' },
      },
      { status: 201 },
    );

  test('shows how much has arrived, and can be cancelled', async () => {
    const { user } = await start([message('Hi')], { [CREATE]: created });
    await choose(file('Plan.pdf', 'application/pdf'));
    FakeUpload.answer = null;
    await user.click(send());
    await waitFor(() => {
      expect(FakeUpload.all).toHaveLength(1);
    });
    act(() => {
      FakeUpload.last.reach(0.64);
    });
    await screen.findByText('Uploading 64%');
    const bar = screen.getByRole('progressbar', { name: 'Uploading' });
    expect(bar.getAttribute('aria-valuenow')).toBe('64');
    // Not read out with every step.
    expect(bar.closest('[aria-live="polite"], [role="status"]')).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    await waitFor(async () => {
      expect((await log()).textContent).not.toContain('Plan.pdf');
    });
    expect(FakeUpload.last.isAborted).toBe(true);
  });

  test('a picture that was refused before its message was sent: another one helps, not the same again', async () => {
    const { user } = await start([message('Hi')], {
      [CREATE]: created,
      [`POST /v1/attachments/${FILE}/complete`]: () =>
        Response.json({ id: FILE, status: 'uploaded' }),
      [SEND]: () => fieldProblem('/content/0/attachment_id', 'rejected'),
    });
    await choose(file('IMG_1.jpg', 'image/jpeg'));
    await user.click(send());
    await screen.findByText(/This picture cannot be read/);
    expect(screen.queryByRole('button', { name: 'Try again' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Choose another file' })).not.toBeNull();
  });

  test('one whose content is something else says so, and another one takes its place', async () => {
    const { user, sent } = await start([message('Hi')], {
      [CREATE]: created,
      [`POST /v1/attachments/${FILE}/complete`]: () =>
        problem(415, { code: 'attachment.type_mismatch' }),
      [SEND]: () => problem(503, { code: 'x' }),
    });
    await choose(file('Costs.xlsx', ''));
    await user.type(screen.getByRole('textbox'), 'For May');
    await user.click(send());
    await screen.findByText(/Not sent\. The content of this file is not XLSX\./);
    expect(screen.queryByRole('button', { name: 'Try again' })).toBeNull();
    const button = screen.getByRole('button', { name: 'Choose another file' });
    const input = button.parentElement?.querySelector('input');
    if (input == null) throw new Error('There is no input');
    fireEvent.change(input, { target: { files: [file('Costs 2.xlsx', '')] } });
    await waitFor(async () => {
      expect((await log()).textContent).not.toContain('Costs.xlsx');
    });
    expect((await log()).textContent).toContain('Costs 2.xlsx');
    expect((await log()).textContent).toContain('For May');
    expect(sent.filter(({ route }) => route === SEND)).toHaveLength(0);
  });
});
