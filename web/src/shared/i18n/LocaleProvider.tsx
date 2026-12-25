import { useEffect, useState, type ReactNode } from 'react';
import { IntlProvider } from 'use-intl';
import { savePreference } from '../preferences';
import { en } from './en';
import { ChooseLocale, initialLocale, type Locale } from './locale';
import { vi } from './vi';

const messages = { vi, en };

export function LocaleProvider({ children }: { children: ReactNode }) {
  const [locale, setLocale] = useState(initialLocale);

  useEffect(() => {
    document.documentElement.lang = locale;
  }, [locale]);

  const choose = (next: Locale) => {
    savePreference('locale', next);
    setLocale(next);
  };

  return (
    <IntlProvider locale={locale} messages={messages[locale]}>
      <ChooseLocale value={choose}>{children}</ChooseLocale>
    </IntlProvider>
  );
}
