import { act, render } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { session } from '../api/session';
import { deleteStores } from '../sync/store';
import { ME, serve, signedIn, TICKET } from '../test/server';
import { FakeSocket } from '../test/tabs';
import { useLiveEngine } from './engine';

function Page() {
  useLiveEngine(ME);
  return null;
}
let stop: () => void;
beforeEach(async () => {
  vi.stubGlobal('WebSocket', FakeSocket);
  FakeSocket.all = [];
  serve({
    'POST /v1/auth/refresh': () => signedIn(),
    'GET /v1/sync/inbox': () => Response.json({ items: [] }),
    [TICKET]: () => Response.json({ ticket: 't', url: 'ws://host/rt/v1' }, { status: 201 }),
  });
  stop = session.start();
  await session.refresh();
});
afterEach(async () => {
  stop();
  vi.restoreAllMocks();
  await deleteStores();
});

test('a tab opened in the background does not take the connection from the one somebody reads', async () => {
  const look = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
  const view = render(<Page />);
  await act(() => new Promise((resolve) => setTimeout(resolve, 50)));
  expect(FakeSocket.all).toHaveLength(0);

  look.mockReturnValue('visible');
  act(() => {
    document.dispatchEvent(new Event('visibilitychange'));
  });
  await vi.waitFor(() => {
    expect(FakeSocket.all).toHaveLength(1);
  });
  view.unmount();
});
