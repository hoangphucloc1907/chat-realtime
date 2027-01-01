import 'fake-indexeddb/auto';
import { cleanup } from '@testing-library/react';
import { afterEach, vi } from 'vitest';
import { createLocks } from './tabs';

const locks = createLocks();

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  localStorage.clear();
  delete document.documentElement.dataset.theme;
  Object.defineProperty(navigator, 'locks', { configurable: true, value: locks });
  locks.clear(); // A test may leave a request without an answer, and its lock with it.
});

// happy-dom does not have it; the tests act as somebody who has used the page.
Object.defineProperty(navigator, 'userActivation', { value: { hasBeenActive: true } });

// The same: one exclusive lock per name, in the order of the requests, which can be withdrawn and stolen. The one of a
// browser is tested in web/e2e/.
Object.defineProperty(navigator, 'locks', { configurable: true, value: locks });

// happy-dom has no layout. Rows of a list are 64 px high here and what scrolls 640 px, so ten rows are on screen.
Object.defineProperty(HTMLElement.prototype, 'offsetHeight', { configurable: true, value: 64 });
Object.defineProperty(HTMLElement.prototype, 'clientHeight', { configurable: true, value: 640 });
// What is inside a scroller is as high as its list says, and scrolling there says so, as in a browser. Without both, a list
// that goes to its end would stay at the top.
Object.defineProperty(HTMLElement.prototype, 'scrollHeight', {
  configurable: true,
  get(this: HTMLElement) {
    const list = this.querySelector<HTMLElement>('[style*="height"]');
    return Math.max(this.clientHeight, parseFloat(list?.style.height ?? '') || 0);
  },
});
Object.defineProperty(HTMLElement.prototype, 'scrollTo', {
  configurable: true,
  value(this: HTMLElement, { top = this.scrollTop }: ScrollToOptions) {
    const reachable = Math.max(0, Math.min(top, this.scrollHeight - this.clientHeight));
    if (reachable === this.scrollTop) return;
    this.scrollTop = reachable;
    requestAnimationFrame(() => this.dispatchEvent(new Event('scroll')));
  },
});

// Without one the app keeps the height of the window; e2e/installable.e2e.ts has the keyboard that lies over it.
Object.defineProperty(window, 'visualViewport', { value: null });
