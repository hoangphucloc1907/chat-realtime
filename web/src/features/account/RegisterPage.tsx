import { Link } from 'react-router';
import { useTranslations } from 'use-intl';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';
import { LinkRequest } from './LinkRequest';

export function RegisterPage() {
  const t = useTranslations('register');
  return (
    <LinkRequest kind="registration" hint={t('hint')}>
      <ScreenTitle>{t('title')}</ScreenTitle>
      <p className={styles.subtitle}>
        {t('haveAccount')} <Link to="/sign-in">{t('signIn')}</Link>
      </p>
    </LinkRequest>
  );
}
