import { useTranslations } from 'use-intl';
import styles from './SampleConversation.module.css';

/** A picture of what the product is for, on wide screens. Decoration, so screen readers skip it. */
export function SampleConversation() {
  const t = useTranslations('sample');
  return (
    <div className={styles.panel} aria-hidden="true">
      <div className={styles.messages}>
        <p className={styles.in}>{t('first')}</p>
        <p className={styles.out}>{t('second')}</p>
        <p className={styles.out}>{t('third')}</p>
        <p className={styles.in}>{t('fourth')}</p>
        <p className={styles.time}>21:47</p>
      </div>
    </div>
  );
}
