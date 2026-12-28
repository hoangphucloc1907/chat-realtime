import { Link } from 'react-router';
import { useTranslations } from 'use-intl';
import styles from './BackToList.module.css';

/** Only where the list is not beside it. */
export function BackToList() {
  const t = useTranslations('chat');
  return (
    <Link to="/" className={styles.back} aria-label={t('back')} title={t('back')}>
      <svg className={styles.icon} viewBox="0 0 20 20" aria-hidden="true">
        <path d="M12.5 4 6.5 10l6 6" />
      </svg>
    </Link>
  );
}
