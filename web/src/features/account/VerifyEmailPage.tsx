import { useEffect, useRef, useState } from 'react';
import { Link, useNavigate } from 'react-router';
import { useTranslations } from 'use-intl';
import { checkVerificationLink, completeRegistration, type LinkCheck } from '../../api/account';
import type { Problem } from '../../api/problem';
import { session } from '../../api/session';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';
import { AccountForm } from './AccountForm';
import { AccountFrame } from './AccountFrame';
import { LinkRequest } from './LinkRequest';
import { useRequest } from '../../data/useRequest';
import { checkDisplayName, checkNewPassword, checkUsername } from './validate';
import { refuseLink, useVerificationLink, type Refusal } from './verificationToken';

/** The page behind the link of the verification email (FR-002). */
export function VerifyEmailPage() {
  const link = useVerificationLink();
  if (link === null) return <NewLink reason="missing" />;
  // The key gives a second link its own screen.
  if (link.refused !== null) return <NewLink key={link.token} reason={link.refused} />;
  return <OpenedLink key={link.token} token={link.token} />;
}

// Used, expired or not a token at all: only a new link helps.
const isRefused = (problem: Problem | null) =>
  problem !== null &&
  (problem.code === 'email_verification.invalid_link' || problem.code.startsWith('token.'));

/** Asks first whether the link still works, so that nobody fills in the form for nothing (OQ-034). */
function OpenedLink({ token }: { token: string }) {
  const t = useTranslations('complete');
  const [check, setCheck] = useState<LinkCheck | null>(null);

  useEffect(() => {
    let isCurrent = true;
    void checkVerificationLink(token).then((result) => {
      if (!isCurrent) return;
      if (isRefused(result.problem)) refuseLink(token, 'expired');
      else setCheck(result);
    });
    return () => {
      isCurrent = false;
    };
  }, [token]);

  if (check !== null) return <CompleteAccount token={token} email={check.email} />;
  return (
    <AccountFrame>
      <p className={styles.subtitle} role="status">
        {t('checking')}
      </p>
    </AccountFrame>
  );
}

/**
 * After these the account may be active all the same: the connection, a proxy or the server failed at an unknown point.
 * `password.check_unavailable` is not one of them: the server answers it before it stores anything.
 */
const MAYBE_STORED = new Set(['network', 'unknown', 'internal_error']);

function CompleteAccount({ token, email }: { token: string; email: string | null }) {
  const t = useTranslations('complete');
  const navigate = useNavigate();
  const { busy, problem, run } = useRequest();
  const answerLost = useRef(false);

  async function send(values: Record<'password' | 'display_name' | 'username', string>) {
    const result = await completeRegistration({ token, ...values });
    if (isRefused(result)) {
      refuseLink(token, answerLost.current ? 'uncertain' : 'expired');
    }
    if (result !== null && MAYBE_STORED.has(result.code)) answerLost.current = true;
    return result;
  }

  /** With the password just set. Whatever goes wrong, the account is ready and the sign-in page helps. */
  function enter(password: string) {
    const toSignIn = () => navigate('/sign-in', { replace: true, state: { accountReady: true } });
    if (email === null) {
      void toSignIn(); // The check of the link did not work, so the address is not known here.
      return;
    }
    let isSignedIn = false;
    void run(
      async () => {
        isSignedIn = (await session.signIn({ email, password })) === null;
        return null;
      },
      () => {
        void (isSignedIn ? navigate('/', { replace: true }) : toSignIn());
      },
    );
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
              enter(values.password);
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
