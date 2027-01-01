import { useTranslations } from 'use-intl';
import styles from './Progress.module.css';

/** How much of a file has arrived. A screen reader can ask for it, but is not told every step. */
export function Progress({ part, onCancel }: { part: number; onCancel: () => void }) {
  const t = useTranslations('files');
  const percent = Math.floor(part * 100);
  return (
    <>
      <span
        className={styles.bar}
        role="progressbar"
        aria-label={t('uploadingLabel')}
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={percent}
      >
        <span style={{ transform: `scaleX(${String(part)})` }} />
      </span>{' '}
      <span aria-hidden="true">{t('uploading', { percent })}</span>{' '}
      <button type="button" className={styles.cancel} onClick={onCancel}>
        {t('cancel')}
      </button>
    </>
  );
}
