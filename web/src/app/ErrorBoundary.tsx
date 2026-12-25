import { Component, type ReactNode } from 'react';
import { useTranslations } from 'use-intl';
import { Button } from '../shared/ui/Button';
import styles from './ErrorBoundary.module.css';

/** Shows a way out instead of an empty page when rendering fails (CG-49). React has no hook for this. */
export class ErrorBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  override state = { failed: false };

  static getDerivedStateFromError() {
    return { failed: true };
  }

  override render() {
    return this.state.failed ? <Crash /> : this.props.children;
  }
}

function Crash() {
  const t = useTranslations('crash');
  return (
    <main className={styles.crash} role="alert">
      <h1>{t('title')}</h1>
      <p>{t('body')}</p>
      <Button
        type="button"
        onClick={() => {
          location.reload();
        }}
      >
        {t('reload')}
      </Button>
    </main>
  );
}
