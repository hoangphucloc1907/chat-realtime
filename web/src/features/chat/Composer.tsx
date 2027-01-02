import { useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslations } from 'use-intl';
import type { Chosen, Thread } from '../../data/threads';
import { ALL_FILES } from '../../shared/files';
import { Button } from '../../shared/ui/Button';
import { Icon } from '../../shared/ui/Icon';
import type { ChosenFiles } from './chosenFiles';
import styles from './Composer.module.css';
import { Tray } from './Tray';

const isFine = ({ obstacle }: Chosen) => obstacle === null;

/** BR-009, in Unicode code points, as the server counts. */
const LIMIT = 4000;

/** Without a physical keyboard Enter starts a new line, and the button sends (design.md §3). */
const isTouchOnly = () => window.matchMedia('(hover: none) and (pointer: coarse)').matches;

export function Composer({
  thread,
  files,
  label,
  onSent,
}: {
  thread: Thread;
  files: ChosenFiles;
  label: string;
  /** What was written is in this browser and on its way. */
  onSent: () => void;
}) {
  const t = useTranslations('messages');
  const tFiles = useTranslations('files');
  const picker = useRef<HTMLInputElement>(null);
  const input = useRef<HTMLTextAreaElement>(null);
  const [text, setText] = useState(thread.draft);
  const [isNotStored, setNotStored] = useState(false);
  const length = Array.from(text.trim()).length;
  const isTooLong = length > LIMIT;
  const { chosen } = files;
  const count = chosen.filter(isFine).length;
  const isEmpty = length === 0 && count === 0;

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
    if (isEmpty || isTooLong) return;
    const taken = files.take();
    void thread.send(text.trim(), taken.filter(isFine)).then((isStored) => {
      setNotStored(!isStored);
      if (isStored) {
        onSent();
        return;
      }
      files.putBack(taken);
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
        <Tray
          chosen={chosen}
          onRemove={(key) => {
            files.remove(key);
            input.current?.focus();
          }}
        />
        <div className={styles.line}>
          <button
            type="button"
            className={styles.add}
            aria-label={tFiles('add')}
            title={tFiles('add')}
            onClick={() => picker.current?.click()}
          >
            <Icon name="clip" />
          </button>
          <input
            ref={picker}
            type="file"
            tabIndex={-1}
            hidden
            multiple
            accept={ALL_FILES}
            aria-label={tFiles('add')}
            onChange={({ currentTarget }) => {
              files.add([...(currentTarget.files ?? [])]);
              currentTarget.value = ''; // The same file again is a change, too.
              input.current?.focus();
            }}
          />
          <textarea
            ref={input}
            className={styles.input}
            rows={1}
            value={text}
            placeholder={
              count === 0 ? label : count === 1 ? tFiles('caption') : tFiles('textAfter', { count })
            }
            aria-label={count === 0 ? label : tFiles('text')}
            aria-invalid={isTooLong || undefined}
            aria-describedby={isTooLong ? 'composer-error' : undefined}
            dir="auto"
            onChange={(event) => {
              write(event.target.value);
            }}
            onKeyDown={onKeyDown}
            onPaste={(event) => {
              // Text from an office program brings a picture of itself along. Plain text alone may be the name of the file.
              const { clipboardData } = event;
              const has = (type: string) => clipboardData.types.includes(type);
              const isFromOffice = has('text/plain') && (has('text/html') || has('text/rtf'));
              if (clipboardData.files.length === 0 || isFromOffice) return;
              event.preventDefault();
              files.add([...clipboardData.files]);
            }}
          />
          <Button type="submit" variant={isEmpty ? 'quiet' : 'primary'}>
            {t('send')}
          </Button>
        </div>
      </div>
    </form>
  );
}
