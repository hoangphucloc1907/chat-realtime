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
