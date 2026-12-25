// The device_id of the last sign-in stays in localStorage, also after signing out (FR-004, F01). It is a random number of
// the server and proves nothing: without the password it opens no session. Sent with the next sign-in, it lets this
// browser keep one entry in the session list (BR-026) and its own limit of attempts.
const KEY = 'chat-core.device';
const UUID = /^[\da-f]{8}(-[\da-f]{4}){3}-[\da-f]{12}$/i;

export function rememberedDevice(): string | undefined {
  try {
    const id = localStorage.getItem(KEY);
    // The server refuses the whole request when this is not a UUID.
    return id !== null && UUID.test(id) ? id : undefined;
  } catch {
    return undefined; // The browser blocks storage: every sign-in is a new device.
  }
}

export function rememberDevice(id: string) {
  try {
    localStorage.setItem(KEY, id);
  } catch {
    // See above.
  }
}

// The first match counts: Edge and Opera also say Chrome, Chrome also says Safari, and Android also says Linux.
const BROWSERS: [RegExp, string][] = [
  [/Edg/, 'Edge'],
  [/OPR/, 'Opera'],
  [/Firefox|FxiOS/, 'Firefox'],
  [/Chrome|CriOS/, 'Chrome'],
  [/Safari/, 'Safari'],
];
const SYSTEMS: [RegExp, string][] = [
  [/Android/, 'Android'],
  [/iPhone|iPad/, 'iOS'],
  [/Windows/, 'Windows'],
  [/Mac OS X/, 'macOS'],
  [/CrOS/, 'ChromeOS'],
  [/Linux/, 'Linux'],
];

/** What the session list calls this browser (FR-007), such as "Chrome on Windows". */
export function deviceName(userAgent = navigator.userAgent) {
  const nameIn = (names: [RegExp, string][]) => names.find(([part]) => part.test(userAgent))?.[1];
  const system = nameIn(SYSTEMS);
  return (nameIn(BROWSERS) ?? 'Browser') + (system === undefined ? '' : ` on ${system}`);
}
