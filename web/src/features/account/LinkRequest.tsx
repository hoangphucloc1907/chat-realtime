import { useState, type ReactNode } from 'react';
import { useLocale, useTranslations } from 'use-intl';
import { requestPasswordLink, requestVerificationLink } from '../../api/account';
import { useRequest } from '../../data/useRequest';
import { AccountForm } from './AccountForm';
import { AccountFrame } from './AccountFrame';
import { OpenEmail } from './OpenEmail';
import { checkEmail } from './validate';

interface LinkRequestProps {
  /** What the link in the email is for. */
  kind: 'registration' | 'password';
  /** The text above the form. */
  children: ReactNode;
  hint?: string;
  /** The text below the form. */
  below?: ReactNode;
}

/** Asks for an email address, sends the link and then says to open it. */
export function LinkRequest({ kind, children, hint, below }: LinkRequestProps) {
  const t = useTranslations('register');
  const tPassword = useTranslations('forgotPassword');
  const locale = useLocale();
  const { busy, problem, run } = useRequest();
  const [email, setEmail] = useState('');
  const [sent, setSent] = useState(false);

  // The language of an account that exists is known to the server.
  const send = (address: string) =>
    kind === 'password'
      ? requestPasswordLink(address)
      : requestVerificationLink({ email: address, locale });

  if (sent) {
    return (
      <OpenEmail
        kind={kind}
        email={email}
        send={send}
        onChange={() => {
          setSent(false);
        }}
      />
    );
  }

  const submitLabel = kind === 'password' ? tPassword('submit') : t('submit');
  return (
    <AccountFrame>
      {children}
      <AccountForm
        fields={[
          {
            name: 'email',
            label: t('email'),
            hint,
            input: { type: 'email', autoComplete: 'email', defaultValue: email },
            check: checkEmail,
          },
        ]}
        submitLabel={busy ? t('submitting') : submitLabel}
        busy={busy}
        problem={problem}
        onSubmit={(values) => {
          void run(
            () => send(values.email),
            () => {
              setEmail(values.email);
              setSent(true);
            },
          );
        }}
      />
      {below}
    </AccountFrame>
  );
}
