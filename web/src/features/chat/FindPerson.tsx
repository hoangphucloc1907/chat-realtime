import { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import { useTranslations } from 'use-intl';
import type { Problem } from '../../api/problem';
import { findPerson } from '../../api/conversations';
import type { Schema } from '../../api/generated/contract';
import { useInbox } from '../../data/inbox';
import { useProblemText } from '../../data/problemText';
import { useSession } from '../../data/session';
import { useRequest } from '../../data/useRequest';
import { Button } from '../../shared/ui/Button';
import { Notice } from '../../shared/ui/Notice';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import { TextField } from '../../shared/ui/TextField';
import styles from './FindPerson.module.css';
import { Picture } from './Picture';

/** Finds somebody by their exact username and opens the 1-1 with them (FR-020, FR-021). */
export function FindPerson({ isFirst = false }: { isFirst?: boolean }) {
  const t = useTranslations('find');
  const current = useSession();
  const search = useRequest();
  const form = useRef<HTMLFormElement>(null);
  const [mistake, setMistake] = useState<Problem | null>(null);
  const [person, setPerson] = useState<Schema<'UserPublic'> | null>(null);
  const textOf = useProblemText();
  const me = current.status === 'signedIn' ? current.user : null;
  const problem = mistake ?? search.problem;

  useEffect(() => {
    form.current?.querySelector<HTMLElement>('[aria-invalid]')?.focus();
  }, [problem]);

  function submit(target: HTMLFormElement) {
    if (search.busy) return;
    const entered = new FormData(target).get('username');
    // People write names with the @ that other applications show.
    const username = (typeof entered === 'string' ? entered : '').trim().replace(/^@\s*/, '');
    setPerson(null);
    setMistake(username === '' ? { code: 'person.required' } : null);
    if (username === '') return;
    void search.run(
      async () => {
        const { data, problem } = await findPerson(username);
        if (data === null) return problem;
        if (data.id === me?.id) return { code: 'person.is_me' };
        setPerson(data);
        return null;
      },
      () => undefined,
    );
  }

  return (
    <div className={styles.content}>
      <ScreenTitle>{isFirst ? t('firstTitle') : t('title')}</ScreenTitle>
      <p className={styles.body}>{t('body')}</p>
      <form
        ref={form}
        className={styles.form}
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          submit(event.currentTarget);
        }}
      >
        <TextField
          name="username"
          label={t('username')}
          placeholder={t('example')}
          error={problem === null ? undefined : textOf(problem)}
          autoComplete="off"
          autoCapitalize="none"
          spellCheck={false}
        />
        <Button type="submit" busy={search.busy}>
          {search.busy ? t('submitting') : t('submit')}
        </Button>
      </form>
      <div role="status">{person !== null && <Found key={person.id} person={person} />}</div>
      {me?.username && <OwnUsername username={me.username} />}
    </div>
  );
}

function Found({ person }: { person: Schema<'UserPublic'> }) {
  const t = useTranslations('find');
  const navigate = useNavigate();
  const inbox = useInbox();
  const { busy, problem, run } = useRequest();
  const textOf = useProblemText();

  function open() {
    let id = '';
    void run(
      async () => {
        const result = await inbox.open(person.id);
        id = result.data?.id ?? '';
        return result.problem;
      },
      () => void navigate(`/c/${id}`),
    );
  }

  return (
    <>
      <div className={styles.found}>
        <Picture
          name={person.display_name}
          id={person.id}
          pictureId={person.avatar_attachment_id}
        />
        <div className={styles.person}>
          <bdi className={styles.name}>{person.display_name}</bdi>
          <span className={styles.username}>@{person.username}</span>
        </div>
        <Button type="button" busy={busy} onClick={open}>
          {busy ? t('opening') : t('open')}
        </Button>
      </div>
      {problem !== null && <Notice tone="danger">{textOf(problem)}</Notice>}
    </>
  );
}

function OwnUsername({ username }: { username: string }) {
  const t = useTranslations('find');
  const [isCopied, setCopied] = useState(false);

  async function copy() {
    try {
      await navigator.clipboard.writeText(username);
      setCopied(true);
    } catch {
      // The browser does not allow it. The name is on the screen and can be selected.
    }
  }

  return (
    <p className={styles.own}>
      <span>{t.rich('yours', { username, strong: (text) => <strong>{text}</strong> })}</span>{' '}
      <button type="button" className={styles.copy} onClick={() => void copy()}>
        <span aria-live="polite">{isCopied ? t('copied') : t('copy')}</span>
      </button>
    </p>
  );
}
