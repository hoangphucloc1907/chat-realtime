import type { ReactNode } from 'react';
import styles from './Notice.module.css';

/** A message about the whole form. Errors interrupt a screen reader, other news wait. */
export function Notice({ tone, children }: { tone: 'info' | 'danger'; children: ReactNode }) {
  return (
    <p className={styles[tone]} role={tone === 'danger' ? 'alert' : 'status'}>
      {children}
    </p>
  );
}
