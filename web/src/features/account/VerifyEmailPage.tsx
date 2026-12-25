import { useRef } from 'react';
import { Link, useNavigate } from 'react-router';
import { useTranslations } from 'use-intl';
import { completeRegistration } from '../../api/account';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';
import { AccountForm } from './AccountForm';
import { AccountFrame } from './AccountFrame';
import { LinkRequest } from './LinkRequest';
import { useRequest } from './useRequest';
import { checkDisplayName, checkNewPassword, checkUsername } from './validate';
import { refuseLink, useVerificationLink, type Refusal } from './verificationToken';

/** The page behind the link of the verification email (FR-002). */
export function VerifyEmailPage() {
  const link = useVerificationLink();
  if (link === null) return <NewLink reason="missing" />;
  // The key gives a second link its own screen.
  if (link.refused !== null) return <NewLink key={link.token} reason={link.refused} />;
  return <CompleteAccount key={link.token} token={link.token} />;
}

/**
 * After these the account may be active all the same: the connection, a proxy or the server failed at an unknown point.
 * `password.check_unavailable` is not one of them: the server answers it before it stores anything.
 */
const MAYBE_STORED = new Set(['network', 'unknown', 'internal_error']);

function CompleteAccount({ token }: { token: string }) {
  const t = useTranslations('complete');
  const navigate = useNavigate();
  const { busy, problem, run } = useRequest();
  const answerLost = useRef(false);

  async function send(values: Record<'password' | 'display_name' | 'username', string>) {
    const result = await completeRegistration({ token, ...values });
    // Used, expired or not a token at all: only a new link helps.
    if (result?.code === 'email_verification.invalid_link' || result?.code.startsWith('token.')) {
      refuseLink(token, answerLost.current ? 'uncertain' : 'expired');
    }
    if (result !== null && MAYBE_STORED.has(result.code)) answerLost.current = true;
    return result;
  }

  return (
    <AccountFrame>
      <ScreenTitle>{t('title')}</ScreenTitle>
      <p className={styles.subtitle}>{t('subtitle')}</p>
      <AccountForm
        fields={[
          {
            name: 'password',
            label: t('password'),
            hint: t('passwordHint'),
            input: { type: 'password', autoComplete: 'new-password' },
            check: checkNewPassword,
          },
          {
            name: 'display_name',
            label: t('displayName'),
            input: { autoComplete: 'name' },
            check: checkDisplayName,
          },
          {
            name: 'username',
            label: t('username'),
            hint: t('usernameHint'),
            // Not `username`: password managers would save it as the sign-in name, which is the email.
            input: { autoComplete: 'off', autoCapitalize: 'none', spellCheck: false },
            check: checkUsername,
          },
        ]}
        submitLabel={busy ? t('submitting') : t('submit')}
        busy={busy}
        problem={problem}
        onSubmit={(values) => {
          void run(
            () => send(values),
            () => {
              // STORY-0304 part 2 signs in here with the password just set.
              void navigate('/sign-in', { replace: true, state: { accountReady: true } });
            },
          );
        }}
      />
    </AccountFrame>
  );
}

function NewLink({ reason }: { reason: Refusal | 'missing' }) {
  const t = useTranslations('link');
  const register = useTranslations('register');
  return (
    <LinkRequest>
      <ScreenTitle>{t(`${reason}Title`)}</ScreenTitle>
      <p className={styles.subtitle}>{t(reason)}</p>
      <p className={styles.subtitle}>
        {register('haveAccount')} <Link to="/sign-in">{register('signIn')}</Link>
      </p>
    </LinkRequest>
  );
}
