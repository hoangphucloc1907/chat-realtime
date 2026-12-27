import { useRef, useState } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { useTranslations } from 'use-intl';
import { changePassword } from '../../api/account';
import { useRequest } from '../../data/useRequest';
import { BackToList } from '../../shared/ui/BackToList';
import { Button } from '../../shared/ui/Button';
import { Checkbox } from '../../shared/ui/Checkbox';
import { Notice } from '../../shared/ui/Notice';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';
import { AccountForm } from './AccountForm';
import { mayBeStored } from './linkToken';
import { checkNewPassword } from './validate';

/** Beside the list of conversations, on a phone instead of it (FR-009). */
export function ChangePasswordPage() {
  const t = useTranslations('changePassword');
  const complete = useTranslations('complete');
  const reset = useTranslations('resetPassword');
  const navigate = useNavigate();
  const { key } = useLocation();
  const { busy, problem, run } = useRequest();
  const [endOthers, setEndOthers] = useState(true);
  /** How often it has worked, and whether the other devices were signed out the last time. */
  const [done, setDone] = useState({ count: 0, others: false });
  const answerLost = useRef(false);

  async function send(values: Record<'current_password' | 'new_password', string>) {
    const result = await changePassword({ ...values, revoke_other_sessions: endOthers });
    if (mayBeStored(result)) answerLost.current = true;
    if (result === null) answerLost.current = false;
    return result?.code === 'current_password.wrong' && answerLost.current
      ? { ...result, code: 'current_password.maybe_changed' }
      : result;
  }

  return (
    <div className={styles.pane}>
      <div className={styles.bar}>
        <BackToList />
      </div>
      <div className={styles.content}>
        <ScreenTitle>{t('title')}</ScreenTitle>
        <div className={styles.news}>
          <Notice tone="info">
            {done.count > 0 && !busy && problem === null && t(done.others ? 'doneOthers' : 'done')}
          </Notice>
        </div>
        <AccountForm
          fields={[
            {
              name: 'current_password',
              label: t('current'),
              input: { type: 'password', autoComplete: 'current-password' },
              check: (password) => (password === '' ? 'current_password.required' : null),
            },
            {
              name: 'new_password',
              label: reset('password'),
              hint: complete('passwordHint'),
              input: { type: 'password', autoComplete: 'new-password' },
              check: checkNewPassword,
            },
          ]}
          submitLabel={busy ? t('submitting') : t('submit')}
          busy={busy}
          problem={problem}
          emptied={done.count}
          onSubmit={(values) => {
            void run(
              () => send(values),
              () => {
                setDone({ count: done.count + 1, others: endOthers });
                setEndOthers(true); // The safe choice again, for the next time.
              },
            );
          }}
          secondary={
            <Button
              type="button"
              variant="secondary"
              onClick={() => {
                // To where they came from. Whoever opened this address directly came from nowhere.
                void (key === 'default' ? navigate('/') : navigate(-1));
              }}
            >
              {t('back')}
            </Button>
          }
        >
          <Checkbox
            label={t('others')}
            hint={t('othersHint')}
            checked={endOthers}
            onChange={setEndOthers}
          />
        </AccountForm>
      </div>
    </div>
  );
}
