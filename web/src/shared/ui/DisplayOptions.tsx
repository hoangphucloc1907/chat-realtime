import { useLocale, useTranslations } from 'use-intl';
import { useChooseLocale } from '../i18n/locale';
import { chooseTheme, useTheme } from '../theme';
import styles from './DisplayOptions.module.css';

/** Switches language and theme. Both follow the browser until the user chooses. */
export function DisplayOptions() {
  const t = useTranslations('display');
  const chooseLocale = useChooseLocale();
  const isDark = useTheme() === 'dark';
  const isVietnamese = useLocale() === 'vi';

  return (
    <div className={styles.options}>
      <button
        type="button"
        className={styles.option}
        lang={isVietnamese ? 'en' : 'vi'}
        onClick={() => {
          chooseLocale(isVietnamese ? 'en' : 'vi');
        }}
      >
        {/* The name of a language is written in that language, so it is not translated. */}
        {isVietnamese ? 'English' : 'Tiếng Việt'}
      </button>
      <button
        type="button"
        className={styles.option}
        aria-label={isDark ? t('useLight') : t('useDark')}
        title={isDark ? t('useLight') : t('useDark')}
        onClick={() => {
          chooseTheme(isDark ? 'light' : 'dark');
        }}
      >
        <svg className={styles.icon} viewBox="0 0 20 20" aria-hidden="true">
          {isDark ? (
            <>
              <circle cx="10" cy="10" r="3.4" />
              <path d="M10 1.8v2M10 16.2v2M1.8 10h2M16.2 10h2M4.2 4.2l1.4 1.4M14.4 14.4l1.4 1.4M4.2 15.8l1.4-1.4M14.4 5.6l1.4-1.4" />
            </>
          ) : (
            <path d="M17 11.6A7.2 7.2 0 0 1 8.4 3a7.2 7.2 0 1 0 8.6 8.6Z" />
          )}
        </svg>
      </button>
    </div>
  );
}
