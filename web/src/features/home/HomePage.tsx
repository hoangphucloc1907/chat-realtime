import { useState } from 'react';
import { useTranslations } from 'use-intl';
import { session } from '../../api/session';
import { useSession } from '../../data/session';
import { Button } from '../../shared/ui/Button';
import { DisplayOptions } from '../../shared/ui/DisplayOptions';
import { Logo } from '../../shared/ui/Logo';
import { Notice } from '../../shared/ui/Notice';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './HomePage.module.css';

/** What signed-in users see. The conversations come with STORY-0315. */
export function HomePage() {
  const t = useTranslations('home');
  const current = useSession();
  const [signingOut, setSigningOut] = useState<'no' | 'running' | 'failed'>('no');

  async function signOut() {
    if (signingOut === 'running') return;
    setSigningOut('running');
    const problem = await session.signOut();
    setSigningOut(problem === null ? 'no' : 'failed');
  }

  return (
    <div className={styles.page}>
      <header className={styles.header}>
        <Logo />
        <DisplayOptions />
        <div className={styles.account}>
          {current.status === 'signedIn' && (
            <bdi className={styles.name}>{current.user.display_name}</bdi>
          )}
          <Button
            type="button"
            variant="secondary"
            busy={signingOut === 'running'}
            onClick={() => {
              void signOut();
            }}
          >
            {signingOut === 'running' ? t('signingOut') : t('signOut')}
          </Button>
        </div>
      </header>
      <main className={styles.content}>
        {signingOut === 'failed' && <Notice tone="danger">{t('signOutFailed')}</Notice>}
        <ScreenTitle>{t('title')}</ScreenTitle>
        <p className={styles.empty}>{t('empty')}</p>
      </main>
    </div>
  );
}
