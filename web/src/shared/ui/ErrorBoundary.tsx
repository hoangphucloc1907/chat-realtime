import { Component, type ReactNode } from 'react';
import { useTranslations } from 'use-intl';
import { Button } from './Button';
import styles from './ErrorBoundary.module.css';

/** Shows a way out instead of an empty area when rendering inside it fails (CG-49). React has no hook for this. */
export class ErrorBoundary extends Component<
  { children: ReactNode; /** Instead of the way out. */ fallback?: ReactNode },
  { failed: boolean }
> {
  override state = { failed: false };

  static getDerivedStateFromError() {
    return { failed: true };
  }

  override render() {
    if (!this.state.failed) return this.props.children;
    return this.props.fallback ?? <Crash />;
  }
}

function Crash() {
  const t = useTranslations('crash');
  return (
    <div className={styles.crash} role="alert">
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
    </div>
  );
}
