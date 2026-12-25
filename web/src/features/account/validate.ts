// The checks a user can fix without asking the server. The server decides; the codes are the same.

/** Only what is surely wrong; the exact pattern belongs to the server. */
export function checkEmail(email: string) {
  if (email === '') return 'email.required';
  return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email) ? null : 'email.invalid_format';
}

// Counted like the server does: Unicode characters of the normalised form (BR-002).
export function checkNewPassword(password: string) {
  const { length } = Array.from(password.normalize('NFKC'));
  if (length === 0) return 'password.required';
  if (length < 12) return 'password.too_short';
  return length > 128 ? 'password.too_long' : null;
}

export function checkDisplayName(name: string) {
  if (name === '') return 'display_name.required';
  return Array.from(name).length > 64 ? 'display_name.too_long' : null;
}

/** BR-001 */
export const checkUsername = (username: string) =>
  /^[a-z0-9_][a-z0-9_.]{1,30}[a-z0-9_]$/.test(username) ? null : 'username.invalid_format';
