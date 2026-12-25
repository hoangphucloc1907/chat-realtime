import { createContext, use } from 'react';
import { readPreference } from '../preferences';

/** The languages of the contract (`Locale`), which also decide the language of the emails. */
export const LOCALES = ['vi', 'en'] as const;
export type Locale = (typeof LOCALES)[number];

const supported = (value: string | null | undefined) =>
  LOCALES.find((locale) => locale === value?.toLowerCase().split('-')[0]);

/** The choice of the user, else the first supported language of the browser (FR-110), else English. */
export const initialLocale = (): Locale =>
  supported(readPreference('locale')) ??
  navigator.languages.map(supported).find((locale) => locale !== undefined) ??
  'en';

export const ChooseLocale = createContext<(locale: Locale) => void>(() => undefined);
export const useChooseLocale = () => use(ChooseLocale);
