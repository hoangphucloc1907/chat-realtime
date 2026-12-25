import { useState } from 'react';
import { useLocale, useTranslations } from 'use-intl';
import { requestVerificationLink } from '../../api/account';
import { Button } from '../../shared/ui/Button';
import { Notice } from '../../shared/ui/Notice';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';
import { AccountFrame } from './AccountFrame';
import { useProblemText } from '../../data/problemText';
import { useRequest } from '../../data/useRequest';

/** After the request for a link. It never says whether the address has an account (TH-11). */
export function OpenEmail({ email, onChange }: { email: string; onChange: () => void }) {
  const t = useTranslations('openEmail');
  const locale = useLocale();
  const textOf = useProblemText();
  const { busy, problem, run } = useRequest();
  const [sentAgain, setSentAgain] = useState(false);

  function sendAgain() {
    if (busy) return;
    setSentAgain(false);
    void run(
      () => requestVerificationLink({ email, locale }),
      () => {
        setSentAgain(true);
      },
    );
  }

  return (
    <AccountFrame>
      <ScreenTitle>{t('title')}</ScreenTitle>
      <p className={styles.body}>
        {t.rich('body', { email, strong: (text) => <strong>{text}</strong> })}
      </p>
      <div className={styles.actions}>
        <Button type="button" busy={busy} onClick={sendAgain}>
          {busy ? t('sending') : t('again')}
        </Button>
        <Button type="button" variant="secondary" onClick={onChange}>
          {t('change')}
        </Button>
      </div>
      {problem && <Notice tone="danger">{textOf(problem)}</Notice>}
      <Notice tone="info">{sentAgain && t('sentAgain')}</Notice>
      <p className={styles.aside}>{t('spam')}</p>
    </AccountFrame>
  );
}
