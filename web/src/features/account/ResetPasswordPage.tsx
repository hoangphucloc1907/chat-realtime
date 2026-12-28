import { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import { useTranslations } from 'use-intl';
import { checkPasswordLink, resetPassword } from '../../api/account';
import { session } from '../../api/session';
import { useRequest } from '../../data/useRequest';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';
import { AccountForm } from './AccountForm';
import { AccountFrame } from './AccountFrame';
import { PasswordLinkRequest } from './ForgotPasswordPage';
import { isLinkRefused, mayBeStored, refuseLink, useEmailLink, type Refusal } from './linkToken';
import { checkNewPassword } from './validate';

/** The page behind the link for a new password (FR-005). */
export function ResetPasswordPage() {
  const link = useEmailLink('/reset-password');
  if (link === null) return <NewLink reason="missing" />;
  // The key gives a second link its own screen.
  if (link.refused !== null) return <NewLink key={link.token} reason={link.refused} />;
  return <OpenedLink key={link.token} token={link.token} />;
}

/** Asks first whether the link still works, so that nobody types a new password for nothing (OQ-037). */
function OpenedLink({ token }: { token: string }) {
  const t = useTranslations('complete');
  const [isChecked, setChecked] = useState(false);

  useEffect(() => {
    let isCurrent = true;
    void checkPasswordLink(token).then((problem) => {
      if (!isCurrent) return;
      // Whatever else goes wrong says nothing about the link.
      if (isLinkRefused(problem)) refuseLink(token, 'expired');
      else setChecked(true);
    });
    return () => {
      isCurrent = false;
    };
  }, [token]);

  if (isChecked) return <NewPassword token={token} />;
  return (
    <AccountFrame>
      <p className={styles.subtitle} role="status">
        {t('checking')}
      </p>
    </AccountFrame>
  );
}

function NewPassword({ token }: { token: string }) {
  const t = useTranslations('resetPassword');
  const complete = useTranslations('complete');
  const navigate = useNavigate();
  const { busy, problem, run } = useRequest();
  const answerLost = useRef(false);

  async function send(password: string) {
    const result = await resetPassword(token, password);
    if (isLinkRefused(result)) refuseLink(token, answerLost.current ? 'uncertain' : 'expired');
    if (mayBeStored(result)) answerLost.current = true;
    // Every session of the account has ended. If this browser had one, it learns it now; one of another account goes on.
    if (result === null && session.current().status !== 'signedOut') void session.refresh();
    return result;
  }

  return (
    <AccountFrame>
      <ScreenTitle>{t('title')}</ScreenTitle>
      <p className={styles.subtitle}>{t('subtitle')}</p>
      <AccountForm
        fields={[
          {
            name: 'new_password',
            label: t('password'),
            hint: complete('passwordHint'),
            input: { type: 'password', autoComplete: 'new-password' },
            check: checkNewPassword,
          },
        ]}
        submitLabel={busy ? t('submitting') : t('submit')}
        busy={busy}
        problem={problem}
        onSubmit={(values) => {
          void run(
            () => send(values.new_password),
            () => {
              void navigate('/sign-in', { replace: true, state: { passwordReset: true } });
            },
          );
        }}
      />
    </AccountFrame>
  );
}

function NewLink({ reason }: { reason: Refusal | 'missing' }) {
  const link = useTranslations('link');
  const t = useTranslations('forgotPassword');
  const texts = {
    expired: [link('expiredTitle'), link('expired')],
    uncertain: [t('uncertainTitle'), t('uncertain')],
    missing: [link('missingTitle'), t('missing')],
  } as const;
  const [title, text] = texts[reason];
  return <PasswordLinkRequest title={title} text={text} />;
}
