import type { ComponentProps } from 'react';
import { useTranslations } from 'use-intl';
import styles from './PasswordField.module.css';
import { TextField } from './TextField';

interface PasswordFieldProps extends Omit<ComponentProps<typeof TextField>, 'type' | 'action'> {
  isShown: boolean;
  onToggle: () => void;
}

/** A password with a button that shows and hides it. Whoever renders it hides it again when the form is sent. */
export function PasswordField({ isShown, onToggle, ...field }: PasswordFieldProps) {
  const t = useTranslations('password');
  const label = isShown ? t('hide') : t('show');

  return (
    <TextField
      {...field}
      type={isShown ? 'text' : 'password'}
      autoCapitalize="none"
      spellCheck={false} // Some browsers send the text to a service for this.
      action={
        <button
          type="button"
          className={styles.toggle}
          aria-label={label}
          title={label}
          onClick={onToggle}
        >
          <svg className={styles.icon} viewBox="0 0 20 20" aria-hidden="true">
            <path d="M1.8 10S4.8 4.4 10 4.4 18.2 10 18.2 10 15.2 15.6 10 15.6 1.8 10 1.8 10Z" />
            <circle cx="10" cy="10" r="2.5" />
            {isShown && <path d="M3.4 16.6 16.6 3.4" />}
          </svg>
        </button>
      }
    />
  );
}
