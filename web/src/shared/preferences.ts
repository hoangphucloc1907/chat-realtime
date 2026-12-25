/** Small display choices of this browser. Never message content, tokens or emails (web rules). */
type Preference = 'theme' | 'locale';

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
