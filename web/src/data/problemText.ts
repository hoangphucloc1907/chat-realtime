import { useFormatter, useTranslations } from 'use-intl';
import type { Problem } from '../api/problem';
import type { Messages } from '../shared/i18n/messages';

/** The codes of the server and of the checks before sending. A code that is not here gets a general text. */
const texts: Record<string, keyof Messages['errors']> = {
  'email.required': 'emailRequired',
  'email.invalid_format': 'emailInvalid',
  'password.required': 'passwordRequired',
  'password.too_short': 'passwordTooShort',
  'password.too_long': 'passwordTooLong',
  'password.invalid_format': 'passwordInvalid',
  'password.breached': 'passwordBreached',
  'password.check_unavailable': 'passwordCheckUnavailable',
  'display_name.required': 'displayNameRequired',
  'display_name.too_long': 'displayNameTooLong',
  'display_name.invalid_format': 'displayNameInvalid',
  'username.required': 'usernameInvalid',
  'username.invalid_format': 'usernameInvalid',
  'username.taken': 'usernameTaken',
  // Registration answers 404 while its flag is off.
  not_found: 'registrationClosed',
  // Sign-in: one text for both fields, so that it does not say which one is wrong (FR-003).
  'auth.invalid_credentials': 'wrongCredentials',
  'auth.session_ended': 'sessionEnded',
  // Also when completing the account: too many passwords are being hashed.
  'auth.busy': 'busy',
  'sign_in.closed': 'signInClosed',
  'person.required': 'personRequired',
  'person.not_found': 'personNotFound',
  'person.is_me': 'personIsMe',
  // The token could not be replaced. If the session had ended, this would be the sign-in page.
  unauthorized: 'network',
  network: 'network',
};

export function useProblemText() {
  const t = useTranslations('errors');
  const format = useFormatter();

  return ({ code, retryAfterSeconds }: Problem) => {
    if (code === 'rate_limited') {
      if (retryAfterSeconds === undefined) return t('rateLimitedUnknown');
      const [amount, unit] =
        retryAfterSeconds < 60
          ? [retryAfterSeconds, 'second']
          : [Math.ceil(retryAfterSeconds / 60), 'minute'];
      return t('rateLimited', {
        wait: format.number(amount, { style: 'unit', unit, unitDisplay: 'long' }),
      });
    }
    return t(texts[code] ?? 'unknown');
  };
}

/** The input an error belongs to, or null when it concerns the whole form. */
export function fieldOf<Field extends string>(
  { code }: Problem,
  fields: readonly Field[],
): Field | null {
  if (code === 'password.check_unavailable') return null; // Nothing is wrong with the password.
  const name = code === 'auth.invalid_credentials' ? 'password' : code.split('.')[0];
  return fields.find((field) => field === name) ?? null;
}
