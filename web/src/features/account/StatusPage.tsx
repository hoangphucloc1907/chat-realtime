import { useCallback, useEffect, useRef, useState } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { useTranslations } from 'use-intl';
import { hideStatus, isStatusHidden } from '../../api/account';
import type { Problem } from '../../api/problem';
import { useProblemText } from '../../data/problemText';
import { BackToList } from '../../shared/ui/BackToList';
import { Button } from '../../shared/ui/Button';
import { Checkbox } from '../../shared/ui/Checkbox';
import { Notice } from '../../shared/ui/Notice';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import styles from './account.module.css';

/**
 * Hides who is online, in both directions (FR-063, BR-016). Beside the list, on a phone instead of it. Whoever believes to
 * be hidden must be: the box shows only what the server has answered, never what this browser remembers.
 */
export function StatusPage() {
  const t = useTranslations('status');
  const navigate = useNavigate();
  const { key } = useLocation();
  const textOf = useProblemText();
  /** What the server has said; null while nobody knows. */
  const [stored, setStored] = useState<boolean | null>(null);
  /** What the user has just chosen, until the server has answered. */
  const [choice, setChoice] = useState<boolean | null>(null);
  const [problem, setProblem] = useState<Problem | null>(null);
  const [isDone, setDone] = useState(false);
  /** Only the answer to the last question counts, and none after leaving the page. */
  const asked = useRef(0);

  const read = useCallback(() => {
    const mine = ++asked.current;
    return isStatusHidden().then((answer) => {
      if (mine !== asked.current) return;
      setStored(answer.data);
      setChoice(null);
      if (answer.problem !== null) setProblem(answer.problem);
    });
  }, []);

  useEffect(() => {
    const questions = asked;
    void read();
    return () => {
      questions.current++;
    };
  }, [read]);

  async function choose(isHidden: boolean) {
    if (choice !== null) return;
    const mine = ++asked.current;
    setChoice(isHidden);
    setDone(false);
    setProblem(null);
    const answer = await hideStatus(isHidden);
    if (mine !== asked.current) return;
    if (answer.data !== null) {
      setStored(answer.data);
      setChoice(null);
      setDone(true);
      return;
    }
    setProblem(answer.problem);
    // It may be stored although no answer has arrived.
    await read();
  }

  const isUnknown = stored === null && choice === null;
  return (
    <div className={styles.pane}>
      <div className={styles.bar}>
        <BackToList />
      </div>
      <div className={styles.content}>
        <ScreenTitle>{t('title')}</ScreenTitle>
        <div className={styles.news}>
          <Notice tone="info">
            {isUnknown && problem === null && t('loading')}
            {isDone && t(stored === true ? 'hidden' : 'shown')}
          </Notice>
        </div>
        <div className={styles.form}>
          {problem !== null && choice === null && (
            <Notice tone="danger">
              {isUnknown && `${t('unknown')} `}
              {textOf(problem)}
            </Notice>
          )}
          {!isUnknown && (
            <Checkbox
              label={t('hide')}
              hint={t('hint')}
              checked={choice ?? stored === true}
              onChange={(isHidden) => void choose(isHidden)}
            />
          )}
          <div className={styles.buttons}>
            {isUnknown && problem !== null && (
              <Button
                type="button"
                onClick={() => {
                  setProblem(null);
                  void read();
                }}
              >
                {t('retry')}
              </Button>
            )}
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
