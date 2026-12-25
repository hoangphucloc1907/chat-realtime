import { cleanup } from '@testing-library/react';
import { afterEach, vi } from 'vitest';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  localStorage.clear();
  delete document.documentElement.dataset.theme;
});

// happy-dom does not have it; the tests act as somebody who has used the page.
Object.defineProperty(navigator, 'userActivation', { value: { hasBeenActive: true } });

// The same: one exclusive lock per name, in the order of the requests. The one of a browser is tested in web/e2e/.
const queues = new Map<string, Promise<unknown>>();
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
