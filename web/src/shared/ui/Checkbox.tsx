import { useId, type ReactNode } from 'react';
import styles from './Checkbox.module.css';

interface CheckboxProps {
  label: string;
  hint: string;
  /** Null while nobody knows: its place is kept, and no box is there that could change by itself. */
  checked: boolean | null;
  onChange: (checked: boolean) => void;
  /** What was chosen is being stored. The box keeps the focus and ignores clicks. */
  isBusy?: boolean;
  /**
   * A line below that is always there, so that nothing moves when it says something; leave both out where there is none. An
   * error interrupts a screen reader, other news wait.
   */
  news?: ReactNode;
  error?: string | null;
}

export function Checkbox({
  label,
  hint,
  checked,
  onChange,
  isBusy = false,
  news,
  error,
}: CheckboxProps) {
  const id = useId();
  const hasLine = news !== undefined || error !== undefined;
  return (
    <div className={styles.field} data-busy={isBusy || undefined}>
      <input
        id={id}
        type="checkbox"
        className={styles.box}
        checked={checked ?? false}
        hidden={checked === null}
        aria-disabled={isBusy || undefined}
        aria-describedby={hasLine ? `${id}-hint ${id}-line` : `${id}-hint`}
        onChange={(event) => {
          if (!isBusy) onChange(event.currentTarget.checked);
        }}
      />
      {checked === null ? (
        <span className={styles.label}>{label}</span>
      ) : (
        <label className={styles.label} htmlFor={id}>
          {label}
        </label>
      )}
      <p id={`${id}-hint`} className={styles.hint}>
        {hint}
      </p>
      {hasLine && (
        <div id={`${id}-line`} className={styles.line}>
          <span role="status">{news}</span>
          {error != null && (
            <span role="alert" className={styles.error}>
              {error}
            </span>
          )}
        </div>
      )}
    </div>
  );
}
