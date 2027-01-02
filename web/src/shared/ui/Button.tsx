import type { ComponentProps } from 'react';
import { Link, type LinkProps } from 'react-router';
import styles from './Button.module.css';

interface ButtonProps extends Omit<ComponentProps<'button'>, 'className'> {
  type: 'submit' | 'button';
  /**
   * `quiet`: the main button while there is nothing to do yet. It works all the same. `plain`: the way out beside a main
   * button.
   */
  variant?: 'primary' | 'secondary' | 'quiet' | 'plain';
  /** A request is running. The button keeps the focus, so it is not `disabled`; the caller ignores further clicks. */
  busy?: boolean;
}

/** Looks like the main button and leads to another page. */
export function ButtonLink(props: Omit<LinkProps, 'className'>) {
  return <Link {...props} className={styles.primary} />;
}

export function Button({ variant = 'primary', busy = false, ...rest }: ButtonProps) {
  return <button {...rest} className={styles[variant]} aria-disabled={busy || undefined} />;
}
