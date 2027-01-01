import { useEffect, useRef, useState } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { useTranslations } from 'use-intl';
import { useProblemText } from '../../data/problemText';
import { useProfilePicture } from '../../data/profilePicture';
import { useSession } from '../../data/session';
import { ONLY_PICTURES } from '../../shared/files';
import { BackToList } from '../../shared/ui/BackToList';
import { Button } from '../../shared/ui/Button';
import { Notice } from '../../shared/ui/Notice';
import { Progress } from '../../shared/ui/Progress';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import { Picture } from './Picture';
import styles from './ProfilePicturePage.module.css';

/** The picture that everybody sees who finds this user (FR-006), as it looks in its usual sizes. */
export function ProfilePicturePage() {
  const t = useTranslations('profilePicture');
  const navigate = useNavigate();
  const { key } = useLocation();
  const current = useSession();
  const { step, chosen, choose, remove, cancel } = useProfilePicture();
  const textOf = useProblemText();
  const input = useRef<HTMLInputElement>(null);
  const url = useUrlOf(chosen);
  if (current.status !== 'signedIn') return null;
  const { id, display_name: name, avatar_attachment_id: pictureId } = current.user;
  const shown = { id, name, pictureId, url };
  const isIdle = step.name === 'idle';

  return (
    <div className={styles.pane}>
      <div className={styles.bar}>
        <BackToList />
      </div>
      <div className={styles.content}>
        <ScreenTitle>{t('title')}</ScreenTitle>
        <div className={styles.pictures}>
          <Picture {...shown} size="large" />
          <Picture {...shown} />
          <Picture {...shown} size="small" />
        </div>
        {step.name === 'uploading' && (
          <p className={styles.step}>
            <Progress part={step.part} onCancel={cancel} />
          </p>
        )}
        <p className={styles.step} role="status">
          {step.name === 'processing' && t('processing')}
        </p>
        {step.name === 'idle' && step.problem !== null && (
          <Notice tone="danger">{textOf(step.problem)}</Notice>
        )}
        {isIdle && (
          <div className={styles.buttons}>
            <Button type="button" onClick={() => input.current?.click()}>
              {pictureId == null ? t('choose') : t('chooseAnother')}
            </Button>
            {pictureId != null && (
              <Button type="button" variant="secondary" onClick={remove}>
                {t('remove')}
              </Button>
            )}
          </div>
        )}
        <input
          ref={input}
          type="file"
          tabIndex={-1}
          hidden
          accept={ONLY_PICTURES}
          aria-label={t('choose')}
          onChange={({ currentTarget }) => {
            const [file] = currentTarget.files ?? [];
            if (file !== undefined) choose(file);
            currentTarget.value = ''; // The same file again is a change, too.
          }}
        />
        <p className={styles.hint}>{t('hint')}</p>
        <div>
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
  );
}

function useUrlOf(file: Blob | null) {
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    if (file === null) return;
    const mine = URL.createObjectURL(file);
    // eslint-disable-next-line react-hooks/set-state-in-effect -- It has to be released again, which a render cannot do.
    setUrl(mine);
    return () => {
      URL.revokeObjectURL(mine);
      setUrl(null);
    };
  }, [file]);
  return url;
}
