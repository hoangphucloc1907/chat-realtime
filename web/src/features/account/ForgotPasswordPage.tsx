import { Link } from 'react-router';
import { useTranslations } from 'use-intl';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';
import { LinkRequest } from './LinkRequest';

/** For somebody who cannot sign in any more (FR-005). It never says whether the address has an account (TH-11). */
export function ForgotPasswordPage() {
  const t = useTranslations('forgotPassword');
  return <PasswordLinkRequest title={t('title')} text={t('subtitle')} />;
}

/** Asks for a link to a new password, also after one that no longer works. */
export function PasswordLinkRequest({ title, text }: { title: string; text: string }) {
  const t = useTranslations('forgotPassword');
  const signIn = useTranslations('signIn');
  return (
    <LinkRequest
      kind="password"
      below={
        <p className={`${styles.subtitle ?? ''} ${styles.below ?? ''}`}>
          {t('remembered')} <Link to="/sign-in">{signIn('title')}</Link>
        </p>
      }
    >
      <ScreenTitle>{title}</ScreenTitle>
      <p className={styles.subtitle}>{text}</p>
    </LinkRequest>
  );
}
