import type { ComponentProps } from 'react';
import styles from './Button.module.css';

interface ButtonProps extends Omit<ComponentProps<'button'>, 'className'> {
  type: 'submit' | 'button';
  variant?: 'primary' | 'secondary';
  /** A request is running. The button keeps the focus, so it is not `disabled`; the caller ignores further clicks. */
  busy?: boolean;
}

export function Button({ variant = 'primary', busy = false, ...rest }: ButtonProps) {
  return <button {...rest} className={styles[variant]} aria-disabled={busy || undefined} />;
}
