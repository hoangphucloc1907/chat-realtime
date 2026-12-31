import { Link, useLocation, useNavigate } from 'react-router';
import { useTranslations } from 'use-intl';
import { session } from '../../api/session';
import { useSession } from '../../data/session';
import { Notice } from '../../shared/ui/Notice';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';
import { AccountFrame } from './AccountFrame';
import { useProblemText } from '../../data/problemText';
import { SignInForm } from './SignInForm';
import { useRequest } from '../../data/useRequest';

export function SignInPage() {
  const t = useTranslations('signIn');
  const { state } = useLocation() as {
    state: { accountReady?: boolean; passwordReset?: boolean } | null;
  };
  const navigate = useNavigate();
  const current = useSession();
  const { busy, problem, run } = useRequest();
  const textOf = useProblemText();
  const hasEnded = current.status === 'signedOut' && current.ended;
  const news = state?.passwordReset
    ? t('passwordReset')
    : state?.accountReady
      ? t('accountReady')
      : hasEnded && textOf({ code: 'auth.session_ended' });

  return (
    <AccountFrame>
      <ScreenTitle>{t('title')}</ScreenTitle>
      {news && problem === null && (
        <div className={styles.notice}>
          <Notice tone="info">{news}</Notice>
        </div>
      )}
      <SignInForm
        busy={busy}
        problem={problem}
        onSubmit={(credentials) => {
          void run(
            () => session.signIn(credentials),
            () => {
              void navigate('/', { replace: true });
            },
          );
        }}
      />
      <p className={styles.links}>
        <Link to="/forgot-password">{t('forgot')}</Link>
        <Link to="/register">{t('register')}</Link>
      </p>
    </AccountFrame>
  );
}
