import type { ReactNode } from 'react';
import { DisplayOptions } from '../../shared/ui/DisplayOptions';
import { Logo } from '../../shared/ui/Logo';
import styles from './account.module.css';

/** The page around registration and verification. */
export function AccountFrame({ children }: { children: ReactNode }) {
  return (
    <div className={styles.frame}>
      <header className={styles.header}>
        <Logo />
        <DisplayOptions />
      </header>
      <main className={styles.content}>{children}</main>
    </div>
  );
}
