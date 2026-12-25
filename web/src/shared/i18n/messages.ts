import type { Locale } from './locale';
import type { vi } from './vi';

/** Vietnamese is the source; a missing or extra key in another language does not compile. */
export type Messages = typeof vi;

declare module 'use-intl' {
  interface AppConfig {
    Locale: Locale;
    Messages: Messages;
  }
}
