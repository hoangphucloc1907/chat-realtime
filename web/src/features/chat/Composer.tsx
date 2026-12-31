import { useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslations } from 'use-intl';
import type { Thread } from '../../data/threads';
import { Button } from '../../shared/ui/Button';
import styles from './Composer.module.css';

/** BR-009, in Unicode code points, as the server counts. */
const LIMIT = 4000;

/** Without a physical keyboard Enter starts a new line, and the button sends (design.md §3). */
const isTouchOnly = () => window.matchMedia('(hover: none) and (pointer: coarse)').matches;

export function Composer({ thread, label }: { thread: Thread; label: string }) {
  const t = useTranslations('messages');
  const input = useRef<HTMLTextAreaElement>(null);
  const [text, setText] = useState(thread.draft);
  const [isNotStored, setNotStored] = useState(false);
  const length = Array.from(text.trim()).length;
  const isTooLong = length > LIMIT;

  // As high as its lines; the styles set the limits.
  useLayoutEffect(() => {
    const element = input.current;
    if (element === null) return;
    element.style.height = 'auto';
    element.style.height = `${String(element.scrollHeight)}px`;
  }, [text]);

  function write(next: string) {
    setText(next);
    thread.keepDraft(next);
  }

  function send() {
    input.current?.focus();
    if (length === 0 || isTooLong) return;
    void thread.send(text.trim()).then((isStored) => {
      setNotStored(!isStored);
      if (isStored) return;
      // Before what was written meanwhile, and also when another conversation is open by now.
      const since = thread.draft();
      write(since === '' ? text : `${text}\n${since}`);
    });
    write('');
  }

  function onKeyDown(event: KeyboardEvent) {
    if (event.key !== 'Enter' || event.shiftKey || isTouchOnly()) return;
    // An input method uses Enter to finish a word. Safari ends the composition before it reports the key, but still
    // with the code 229.
    // eslint-disable-next-line @typescript-eslint/no-deprecated -- There is no other sign of it in Safari.
    if (event.nativeEvent.isComposing || event.keyCode === 229) return;
    event.preventDefault();
    if (!event.repeat) send();
  }

  return (
    <form
      className={styles.composer}
      onSubmit={(event) => {
        event.preventDefault();
        send();
      }}
    >
      {isTooLong && (
        <p id="composer-error" className={styles.error} role="alert">
          {t('tooLong', { limit: LIMIT, count: length })}
        </p>
      )}
      {isNotStored && (
        <p className={styles.error} role="alert">
          {t('notStored')}
        </p>
      )}
      <div className={styles.box}>
        <textarea
          ref={input}
          className={styles.input}
          rows={1}
          value={text}
          placeholder={label}
          aria-label={label}
          aria-invalid={isTooLong || undefined}
          aria-describedby={isTooLong ? 'composer-error' : undefined}
          dir="auto"
          onChange={(event) => {
            write(event.target.value);
          }}
          onKeyDown={onKeyDown}
        />
        <Button type="submit" variant={length === 0 ? 'quiet' : 'primary'}>
          {t('send')}
        </Button>
      </div>
    </form>
  );
}
