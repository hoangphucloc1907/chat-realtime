import { useSyncExternalStore } from 'react';
import { savePreference } from './preferences';

export type Theme = 'light' | 'dark';

const systemIsDark = matchMedia('(prefers-color-scheme: dark)');
const listeners = new Set<() => void>();

function subscribe(listener: () => void) {
  listeners.add(listener);
  systemIsDark.addEventListener('change', listener);
  return () => {
    listeners.delete(listener);
    systemIsDark.removeEventListener('change', listener);
  };
}

// public/theme.js has set the attribute when the user chose a theme earlier.
function currentTheme(): Theme {
  const chosen = document.documentElement.dataset.theme;
  if (chosen === 'light' || chosen === 'dark') return chosen;
  return systemIsDark.matches ? 'dark' : 'light';
}

/** The theme on screen: the choice of the user, or that of the system. */
export const useTheme = () => useSyncExternalStore(subscribe, currentTheme);

export function chooseTheme(theme: Theme) {
  document.documentElement.dataset.theme = theme;
  // The bar that the system draws above an installed app, in the colour of the same theme (web/vite/installable.ts).
  for (const bar of document.querySelectorAll<HTMLMetaElement>('meta[name="theme-color"]')) {
    bar.media = bar.dataset.theme === theme ? 'all' : 'not all';
  }
  savePreference('theme', theme);
  for (const listener of listeners) listener();
}
