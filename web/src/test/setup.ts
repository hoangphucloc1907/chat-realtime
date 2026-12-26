import 'fake-indexeddb/auto';
import { cleanup } from '@testing-library/react';
import { afterEach, vi } from 'vitest';

const queues = new Map<string, Promise<unknown>>();

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  localStorage.clear();
  delete document.documentElement.dataset.theme;
  queues.clear(); // A test may leave a request without an answer, and its lock with it.
});

// happy-dom does not have it; the tests act as somebody who has used the page.
Object.defineProperty(navigator, 'userActivation', { value: { hasBeenActive: true } });

// The same: one exclusive lock per name, in the order of the requests. The one of a browser is tested in web/e2e/.
Object.defineProperty(navigator, 'locks', {
  value: {
    request: (name: string, work: () => Promise<unknown>) => {
      const result = (queues.get(name) ?? Promise.resolve()).then(work);
      queues.set(
        name,
        result.catch(() => undefined),
      );
      return result;
    },
  },
});

// happy-dom has no layout. Rows of a list are 64 px high here and what scrolls 640 px, so ten rows are on screen.
Object.defineProperty(HTMLElement.prototype, 'offsetHeight', { configurable: true, value: 64 });
Object.defineProperty(HTMLElement.prototype, 'clientHeight', { configurable: true, value: 640 });
