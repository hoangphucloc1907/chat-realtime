import { useId, type ComponentProps, type ReactNode } from 'react';
import styles from './TextField.module.css';

interface TextFieldProps extends Omit<
  ComponentProps<'input'>,
  'id' | 'className' | 'aria-invalid' | 'aria-describedby'
> {
  label: string;
  name: string;
  hint?: string | undefined;
  error?: string | undefined;
  /** A button inside the input, at its end. */
  action?: ReactNode;
  /** Beside the label, but after the input for the keyboard. */
  aside?: ReactNode;
}

/** An input with its label above, and hint and error below (design.md §3, forms). */
export function TextField({ label, hint, error, action, aside, ...input }: TextFieldProps) {
  const id = useId();
  const hintId = `${id}-hint`;
  const errorId = `${id}-error`;
  const describedBy = [error && errorId, hint && hintId].filter(Boolean).join(' ');

  return (
    <div className={styles.field}>
      <label className={styles.label} htmlFor={id}>
        {label}
      </label>
      <div className={styles.box}>
        <input
          {...input}
          id={id}
          className={styles.input}
          aria-invalid={error ? true : undefined}
          aria-describedby={describedBy || undefined}
        />
        {action}
      </div>
      {aside && <div className={styles.aside}>{aside}</div>}
      {error && (
        <p id={errorId} className={styles.error}>
          {error}
        </p>
      )}
      {hint && (
        <p id={hintId} className={styles.hint}>
          {hint}
        </p>
      )}
    </div>
  );
}
