import { useState, type ReactNode } from 'react';
import { useTranslations } from 'use-intl';
import type { Problem } from '../../api/problem';
import { Button } from '../../shared/ui/Button';
import { Notice } from '../../shared/ui/Notice';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';
import { AccountFrame } from './AccountFrame';
import { useProblemText } from '../../data/problemText';
import { useRequest } from '../../data/useRequest';

/** After the request for a link. It never says whether the address has an account (TH-11). */
export function OpenEmail({
  kind,
  email,
  send,
  onChange,
}: {
  kind: 'registration' | 'password';
  email: string;
  send: (email: string) => Promise<Problem | null>;
  onChange: () => void;
}) {
  const t = useTranslations('openEmail');
  const tPassword = useTranslations('forgotPassword');
  const textOf = useProblemText();
  const { busy, problem, run } = useRequest();
  const [sentAgain, setSentAgain] = useState(false);

  function sendAgain() {
    if (busy) return;
    setSentAgain(false);
    void run(
      () => send(email),
      () => {
        setSentAgain(true);
      },
    );
  }

  const values = { email, strong: (text: ReactNode) => <strong>{text}</strong> };
  return (
    <AccountFrame>
      <ScreenTitle>{kind === 'password' ? tPassword('openTitle') : t('title')}</ScreenTitle>
      <p className={styles.body}>
        {kind === 'password' ? tPassword.rich('openBody', values) : t.rich('body', values)}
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
