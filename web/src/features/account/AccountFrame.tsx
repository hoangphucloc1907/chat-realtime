import type { ReactNode } from 'react';
import { DisplayOptions } from '../../shared/ui/DisplayOptions';
import { Logo } from '../../shared/ui/Logo';
import styles from './account.module.css';

/** Every page for somebody without a session, and those behind the links of emails: one sheet on a dark ground. */
export function AccountFrame({ children }: { children: ReactNode }) {
  return (
    <div className={styles.ground}>
      <div className={styles.sheet}>
        <header className={styles.header}>
          <Logo />
          <DisplayOptions />
        </header>
        <main className={styles.main}>{children}</main>
      </div>
    </div>
  );
}
