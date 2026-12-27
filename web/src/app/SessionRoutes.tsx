import { useState } from 'react';
import { Navigate, Outlet, useLocation } from 'react-router';
import { useTranslations } from 'use-intl';
import { session } from '../api/session';
import { useSession } from '../data/session';
import { Button } from '../shared/ui/Button';
import { Logo } from '../shared/ui/Logo';
import { ScreenTitle } from '../shared/ui/ScreenTitle';
import styles from './SessionRoutes.module.css';

/** The routes inside need a session. Without an answer of the server nobody is sent to sign in: they may have one. */
export function SignedIn() {
  const { status } = useSession();
  if (status === 'signedIn') return <Outlet />;
  if (status === 'signedOut') return <Navigate to="/sign-in" replace />;
  return status === 'restoring' ? <Opening /> : <Unreachable />;
}

/**
 * Registration and sign-in are of no use to somebody who is signed in, also in another tab. Except after completing the
 * registration or resetting the password of another account: they have to learn that it is ready, and can change to it.
 */
export function SignedOut() {
  const { state } = useLocation() as {
    state: { accountReady?: boolean; passwordReset?: boolean } | null;
  };
  const isSignedIn = useSession().status === 'signedIn';
  const isAboutAnother = state?.accountReady === true || state?.passwordReset === true;
  return isSignedIn && !isAboutAnother ? <Navigate to="/" replace /> : <Outlet />;
}

function Opening() {
  const t = useTranslations('session');
  return (
    <main className={styles.page}>
      <Logo />
      <p className={styles.text} role="status">
        {t('opening')}
      </p>
    </main>
  );
}

function Unreachable() {
  const t = useTranslations('session');
  const [busy, setBusy] = useState(false);

  async function retry() {
    if (busy) return;
    setBusy(true);
    await session.refresh();
    setBusy(false);
  }

  return (
    <main className={styles.page}>
      <Logo />
      <ScreenTitle>{t('unreachableTitle')}</ScreenTitle>
      <p className={styles.text} role="status">
        {t('unreachable')}
      </p>
      <div>
        <Button
          type="button"
          busy={busy}
          onClick={() => {
            void retry();
          }}
        >
          {busy ? t('retrying') : t('retry')}
        </Button>
      </div>
    </main>
  );
}
