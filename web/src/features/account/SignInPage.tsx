import { Link, useLocation, useNavigate } from 'react-router';
import { useTranslations } from 'use-intl';
import { session } from '../../api/session';
import { useSession } from '../../data/session';
import { DisplayOptions } from '../../shared/ui/DisplayOptions';
import { Logo } from '../../shared/ui/Logo';
import { Notice } from '../../shared/ui/Notice';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';
import { SampleConversation } from './SampleConversation';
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
    <div className={styles.split}>
      <div className={styles.signIn}>
        <header className={styles.header}>
          <DisplayOptions />
        </header>
        <main className={styles.content}>
          <div className={styles.brand}>
            <Logo />
          </div>
          <ScreenTitle>{t('title')}</ScreenTitle>
          <p className={styles.subtitle}>
            {t('noAccount')} <Link to="/register">{t('register')}</Link>
          </p>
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
        </main>
      </div>
      <SampleConversation />
    </div>
  );
}
