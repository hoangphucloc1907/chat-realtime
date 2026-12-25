import { useEffect, useRef, useState, type ComponentProps } from 'react';
import type { Problem } from '../../api/problem';
import { Button } from '../../shared/ui/Button';
import { Notice } from '../../shared/ui/Notice';
import { TextField } from '../../shared/ui/TextField';
import styles from './account.module.css';
import { fieldOf, useProblemText } from './problemText';

interface Field<Name extends string> {
  name: Name;
  label: string;
  hint?: string | undefined;
  input: Pick<
    ComponentProps<'input'>,
    'type' | 'autoComplete' | 'autoCapitalize' | 'spellCheck' | 'defaultValue'
  >;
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
}: AccountFormProps<Name>) {
  const form = useRef<HTMLFormElement>(null);
  const [mistakes, setMistakes] = useState<Problem[]>([]);
  const textOf = useProblemText();

  const names = fields.map(({ name }) => name);
  const problems = mistakes.length === 0 && problem !== null ? [problem] : mistakes;
  const general = problems.find((each) => fieldOf(each, names) === null);

  useEffect(() => {
    form.current?.querySelector<HTMLElement>('[aria-invalid]')?.focus();
  }, [mistakes, problem]);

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
    if (found.length === 0) onSubmit(values);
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
      {fields.map(({ input, name, label, hint }) => {
        const mistake = problems.find((each) => fieldOf(each, names) === name);
        return (
          <TextField
            {...input}
            key={name}
            name={name}
            label={label}
            hint={hint}
            error={mistake && textOf(mistake)}
          />
        );
      })}
      {general && <Notice tone="danger">{textOf(general)}</Notice>}
      <Button type="submit" busy={busy}>
        {submitLabel}
      </Button>
    </form>
  );
}
