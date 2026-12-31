import { useLocale, useTranslations } from 'use-intl';
import type { SeenPresence } from '../../data/presence';

const HOUR = 60;
const DAY = 24 * HOUR;

/** "Online", "Last seen 5 minutes ago". Nothing here asks the clock of this computer, which may be wrong. */
export function usePresenceText() {
  const t = useTranslations('presence');
  const locale = useLocale();
  return (presence: SeenPresence | undefined) => {
    if (presence === undefined) return null;
    if (presence.status === 'online') return t('online');
    const { seenAt, minutesAgo: ago } = presence;
    if (seenAt === null) return t('offline');
    if (ago < 1) return t('justNow');
    if (ago < HOUR) return t('minutes', { count: ago });
    if (ago < DAY) return t('hours', { count: Math.floor(ago / HOUR) });
    if (ago < 7 * DAY) return t('days', { count: Math.floor(ago / DAY) });
    const date = new Intl.DateTimeFormat(locale, { dateStyle: 'medium' }).format(new Date(seenAt));
    return t('on', { date });
  };
}
