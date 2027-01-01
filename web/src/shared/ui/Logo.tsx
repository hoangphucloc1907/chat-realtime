import { PRODUCT_NAME } from '../brand';
import { MARK } from '../mark';
import styles from './Logo.module.css';

/** The mark with the name of the product. */
export function Logo() {
  return (
    <span className={styles.logo}>
      <svg
        className={styles.mark}
        viewBox={`0 0 ${String(MARK.size)} ${String(MARK.size)}`}
        aria-hidden="true"
      >
        <path d={MARK.path} />
        <circle className={styles.dot} {...MARK.dot} />
      </svg>
      {PRODUCT_NAME}
    </span>
  );
}
