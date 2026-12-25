import { useState } from 'react';
import { Link, useLocation } from 'react-router';
import { useTranslations } from 'use-intl';
import { DisplayOptions } from '../../shared/ui/DisplayOptions';
import { Logo } from '../../shared/ui/Logo';
import { Notice } from '../../shared/ui/Notice';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';
import { SampleConversation } from './SampleConversation';
import { SignInForm } from './SignInForm';

export function SignInPage() {
  const t = useTranslations('signIn');
  const { state } = useLocation() as { state: { accountReady?: boolean } | null };
  // Part 2 of STORY-0304 replaces this with POST /v1/auth/login (STORY-0102).
  const [tried, setTried] = useState(false);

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
          {(tried || state?.accountReady) && (
            <div className={styles.notice}>
              {tried ? (
                <Notice tone="danger">{t('notAvailable')}</Notice>
              ) : (
                <Notice tone="info">{t('accountReady')}</Notice>
              )}
            </div>
          )}
          <SignInForm
            busy={false}
            problem={null}
            onSubmit={() => {
              setTried(true);
            }}
          />
        </main>
      </div>
      <SampleConversation />
    </div>
  );
}
