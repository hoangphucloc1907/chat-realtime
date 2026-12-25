import { PRODUCT_NAME } from '../brand';
import styles from './Logo.module.css';

/** The sketched logo with the name of the product (OQ-031). */
export function Logo() {
  return (
    <span className={styles.logo}>
      <svg className={styles.mark} viewBox="0 0 22 22" aria-hidden="true">
        <path d="M7 0h8a7 7 0 0 1 7 7v13a2 2 0 0 1-2 2H7a7 7 0 0 1-7-7V7a7 7 0 0 1 7-7Z" />
        <circle className={styles.dot} cx="14.5" cy="14.5" r="3.5" />
      </svg>
      {PRODUCT_NAME}
    </span>
  );
}
