import { useEffect, useRef, useState, type ComponentProps, type ReactNode } from 'react';
import type { Problem } from '../../api/problem';
import { Button } from '../../shared/ui/Button';
import { Notice } from '../../shared/ui/Notice';
import { PasswordField } from '../../shared/ui/PasswordField';
import { TextField } from '../../shared/ui/TextField';
import styles from './account.module.css';
import { fieldOf, useProblemText } from '../../data/problemText';

interface Field<Name extends string> {
  name: Name;
  label: string;
  hint?: string | undefined;
  input: Pick<
    ComponentProps<'input'>,
    'type' | 'autoComplete' | 'autoCapitalize' | 'spellCheck' | 'defaultValue'
  >;
  /** A link beside the label. */
  aside?: ReactNode;
  /** The code of what is wrong with the value, checked before sending. */
  check: (value: string) => string | null;
}

interface AccountFormProps<Name extends string> {
  fields: Field<Name>[];
  submitLabel: string;
  busy: boolean;
  /** What came back from the last request. */
  problem: Problem | null;
  onSubmit: (values: Record<Name, string>) => void;
  /** More to choose, between the fields and the button. */
  children?: ReactNode;
  /** A second button beside the first one. */
  secondary?: ReactNode;
  /** The fields are emptied when this changes. */
  emptied?: number;
}

/**
 * The form of every account screen. The inputs keep their own values, so passwords are not in React state and nothing
 * that was entered is lost after an error.
 */
export function AccountForm<Name extends string>({
  fields,
  submitLabel,
  busy,
  problem,
  onSubmit,
  children,
  secondary,
  emptied = 0,
}: AccountFormProps<Name>) {
  const form = useRef<HTMLFormElement>(null);
  const [mistakes, setMistakes] = useState<Problem[]>([]);
  const [shown, setShown] = useState<Name | null>(null);
  const textOf = useProblemText();

  const names = fields.map(({ name }) => name);
  const problems = mistakes.length === 0 && problem !== null ? [problem] : mistakes;
  const general = problems.find((each) => fieldOf(each, names) === null);

  useEffect(() => {
    form.current?.querySelector<HTMLElement>('[aria-invalid]')?.focus();
  }, [mistakes, problem]);

  useEffect(() => {
    if (emptied === 0) return;
    // Not reset(): it would also change what the caller has put into the form, without the caller noticing.
    for (const input of form.current?.querySelectorAll('input') ?? []) {
      if (input.type !== 'checkbox') input.value = '';
    }
  }, [emptied]);

  function submit(target: HTMLFormElement) {
    if (busy) return;
    const data = new FormData(target);
    const values = {} as Record<Name, string>;
    const found: Problem[] = [];
    for (const { name, input, check } of fields) {
      const entered = data.get(name);
      const value = typeof entered === 'string' ? entered : '';
      values[name] = input.type === 'password' ? value : value.trim();
      const code = check(values[name]);
      if (code !== null) found.push({ code });
    }
    setMistakes(found);
    if (found.length > 0) return;
    setShown(null);
    onSubmit(values);
  }

  return (
    <form
      ref={form}
      className={styles.form}
      noValidate // The browser would show its own texts, in its own language.
      onSubmit={(event) => {
        event.preventDefault();
        submit(event.currentTarget);
      }}
    >
      {fields.map(({ input, name, label, hint, aside }) => {
        const mistake = problems.find((each) => fieldOf(each, names) === name);
        const field = { ...input, name, label, hint, aside, error: mistake && textOf(mistake) };
        if (input.type !== 'password') return <TextField key={name} {...field} />;
        return (
          <PasswordField
            key={name}
            {...field}
            isShown={shown === name}
            onToggle={() => {
              setShown(shown === name ? null : name);
            }}
          />
        );
      })}
      {general && <Notice tone="danger">{textOf(general)}</Notice>}
      {children}
      <div className={secondary ? styles.buttons : styles.button}>
        <Button type="submit" busy={busy}>
          {submitLabel}
        </Button>
        {secondary}
      </div>
    </form>
  );
}
