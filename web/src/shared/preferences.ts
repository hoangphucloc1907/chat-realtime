/**
 * Small choices of this browser. Never message content, tokens or emails (web rules). `push-owner` is the ID of the user
 * who has turned notifications on here, and `push-declined` that nobody wants to be asked again.
 */
type Preference = 'theme' | 'locale' | 'push-owner' | 'push-declined';

const key = (name: Preference) => `chat-core.${name}`;

export function readPreference(name: Preference): string | null {
  try {
    return localStorage.getItem(key(name));
  } catch {
    return null; // The browser blocks storage.
  }
}

export function savePreference(name: Preference, value: string) {
  try {
    localStorage.setItem(key(name), value);
  } catch {
    // The choice then lasts until the page is reloaded.
  }
}

export function removePreference(name: Preference) {
  try {
    localStorage.removeItem(key(name));
  } catch {
    // Nothing was stored either.
  }
}
