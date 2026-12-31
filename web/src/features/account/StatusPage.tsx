import { useEffect, useRef, useState } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { useTranslations } from 'use-intl';
import { hideStatus, readProfile } from '../../api/account';
import { useProblemText } from '../../data/problemText';
import { useSession } from '../../data/session';
import { useRequest } from '../../data/useRequest';
import { BackToList } from '../../shared/ui/BackToList';
import { Button } from '../../shared/ui/Button';
import { Checkbox } from '../../shared/ui/Checkbox';
import { Notice } from '../../shared/ui/Notice';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';

/** Hides who is online, in both directions (FR-063, BR-016). Beside the list, on a phone instead of it. */
export function StatusPage() {
  const t = useTranslations('status');
  const navigate = useNavigate();
  const { key } = useLocation();
  const textOf = useProblemText();
  const { busy, problem, run } = useRequest();
  const current = useSession();
  const stored = current.status === 'signedIn' && current.user.presence_hidden;
  /** What the user has just chosen, until the server has answered. */
  const [choice, setChoice] = useState(stored);
  const [isDone, setDone] = useState(false);
  const hasChosen = useRef(false);

  useEffect(() => {
    // Another device may have changed it. What is chosen here meanwhile is newer than the answer.
    void readProfile(() => !hasChosen.current);
  }, []);

  function choose(isHidden: boolean) {
    if (busy) return;
    hasChosen.current = true;
    setChoice(isHidden);
    setDone(false);
    void run(
      () => hideStatus(isHidden),
      () => {
        setDone(true);
      },
    );
  }

  return (
    <div className={styles.pane}>
      <div className={styles.bar}>
        <BackToList />
      </div>
      <div className={styles.content}>
        <ScreenTitle>{t('title')}</ScreenTitle>
        <div className={styles.news}>
          <Notice tone="info">{isDone && !busy && t(stored ? 'hidden' : 'shown')}</Notice>
        </div>
        <div className={styles.form}>
          {problem !== null && !busy && <Notice tone="danger">{textOf(problem)}</Notice>}
          <Checkbox
            label={t('hide')}
            hint={t('hint')}
            checked={busy ? choice : stored}
            onChange={choose}
          />
          <div className={styles.buttons}>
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
          </div>
        </div>
      </div>
    </div>
  );
}
