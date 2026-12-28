import { Link } from 'react-router';
import { useTranslations } from 'use-intl';
import type { Problem } from '../../api/problem';
import { AccountForm } from './AccountForm';
import { checkEmail } from './validate';

export interface Credentials {
  email: string;
  password: string;
}

interface SignInFormProps {
  busy: boolean;
  problem: Problem | null;
  onSubmit: (credentials: Credentials) => void;
}

/** The form and its error states; whoever renders it does the signing in. */
export function SignInForm(props: SignInFormProps) {
  const t = useTranslations('signIn');
  return (
    <AccountForm
      {...props}
      fields={[
        {
          name: 'email',
          label: t('email'),
          input: { type: 'email', autoComplete: 'username' },
          check: checkEmail,
        },
        {
          name: 'password',
          label: t('password'),
          input: { type: 'password', autoComplete: 'current-password' },
          aside: <Link to="/forgot-password">{t('forgot')}</Link>,
          check: (password) => (password === '' ? 'password.required' : null),
        },
      ]}
      submitLabel={props.busy ? t('submitting') : t('submit')}
    />
  );
}
