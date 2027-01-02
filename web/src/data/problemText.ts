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
  'new_password.required': 'passwordRequired',
  'new_password.invalid_format': 'passwordInvalid',
  'current_password.required': 'currentPasswordRequired',
  'current_password.wrong': 'currentPasswordWrong',
  'current_password.maybe_changed': 'currentPasswordMaybeChanged',
  // Too long, or with characters that no password can have.
  'current_password.too_long': 'currentPasswordWrong',
  'current_password.invalid_format': 'currentPasswordWrong',
  'password_reset.closed': 'passwordResetClosed',
  'password_change.closed': 'passwordChangeClosed',
  'profile.closed': 'profileClosed',
  'muting.closed': 'profileClosed',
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
  'files.closed': 'filesClosed',
  'file.gone': 'fileGone',
  'file.lost': 'fileLost',
  'file.empty': 'fileEmpty',
  'attachment.too_large': 'fileTooLarge',
  'attachment.type_not_allowed': 'fileType',
  'attachment.type_mismatch': 'fileMismatch',
  'attachment.rejected': 'fileRejected',
  'content/0/attachment_id.rejected': 'fileRejected',
  'avatar_attachment_id.rejected': 'fileRejected',
  'picture.type': 'pictureType',
  'picture.slow': 'pictureSlow',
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
  // The rules for passwords (`password.too_short`) are about the new one where there is one.
  const other = name === 'password' ? 'new_password' : name;
  return fields.find((field) => field === name) ?? fields.find((field) => field === other) ?? null;
}
