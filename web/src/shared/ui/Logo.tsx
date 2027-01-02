import { PRODUCT_NAME } from '../brand';
import { MARK } from '../mark';
import styles from './Logo.module.css';

const box = (room: number) =>
  [-room, -room, MARK.size + 2 * room, MARK.size + 2 * room].map(String).join(' ');

/** The icon of the installed app, as the system shows it beside a notification (web/vite/icon.ts). */
export function AppIcon({ className = '' }: { className?: string | undefined }) {
  return (
    <svg className={`${styles.app ?? ''} ${className}`} viewBox={box(13)} aria-hidden="true">
      <path d={MARK.path} />
      <circle {...MARK.dot} />
    </svg>
  );
}

/** The mark with the name of the product. */
export function Logo() {
  return (
    <span className={styles.logo}>
      <svg className={styles.mark} viewBox={box(0)} aria-hidden="true">
        <path d={MARK.path} />
        <circle className={styles.dot} {...MARK.dot} />
      </svg>
      {PRODUCT_NAME}
    </span>
  );
}
