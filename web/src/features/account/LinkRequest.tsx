import { useState, type ReactNode } from 'react';
import { useLocale, useTranslations } from 'use-intl';
import { requestVerificationLink } from '../../api/account';
import { AccountForm } from './AccountForm';
import { AccountFrame } from './AccountFrame';
import { OpenEmail } from './OpenEmail';
import { useRequest } from '../../data/useRequest';
import { checkEmail } from './validate';

/** Asks for an email address, sends the link and then says to open it. `children` is the text above the form. */
export function LinkRequest({ children, hint }: { children: ReactNode; hint?: string }) {
  const t = useTranslations('register');
  const locale = useLocale();
  const { busy, problem, run } = useRequest();
  const [email, setEmail] = useState('');
  const [sent, setSent] = useState(false);

  if (sent) {
    return (
      <OpenEmail
        email={email}
        onChange={() => {
          setSent(false);
        }}
      />
    );
  }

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
        submitLabel={busy ? t('submitting') : t('submit')}
        busy={busy}
        problem={problem}
        onSubmit={(values) => {
          void run(
            () => requestVerificationLink({ email: values.email, locale }),
            () => {
              setEmail(values.email);
              setSent(true);
            },
          );
        }}
      />
    </AccountFrame>
  );
}
