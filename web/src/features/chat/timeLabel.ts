const DAY = 24 * 60 * 60 * 1000;

/** Rounded, because a day has 23 or 25 hours when the clocks change. */
const daysBefore = (today: number, midnight: number) => Math.round((today - midnight) / DAY);

/** 09:48 */
export const clock = (iso: string, locale: string) =>
  new Intl.DateTimeFormat(locale, { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(
    new Date(iso),
  );

/** The line above the messages of a day, given by its midnight: today, yesterday, Monday, February 3, 2025. */
export function dayLabel(
  midnight: number,
  today: number,
  locale: string,
  todayText: string,
  yesterday: string,
) {
  const days = daysBefore(today, midnight);
  if (days <= 0) return todayText;
  if (days === 1) return yesterday;
  return new Intl.DateTimeFormat(
    locale,
    days < 7 ? { weekday: 'long' } : { dateStyle: 'long' },
  ).format(midnight);
}

/** When something happened, as short as it is still clear: 09:48, yesterday, Monday, Feb 3, 2025. `today` is the last midnight. */
export function timeLabel(iso: string, today: number, locale: string, yesterday: string) {
  const time = new Date(iso);
  const days = daysBefore(today, new Date(time).setHours(0, 0, 0, 0));
  const format = (options: Intl.DateTimeFormatOptions) =>
    new Intl.DateTimeFormat(locale, options).format(time);
  // The clock of the server may be a little ahead of this one.
  if (days <= 0) return clock(iso, locale);
  if (days === 1) return yesterday;
  return days < 7 ? format({ weekday: 'long' }) : format({ dateStyle: 'medium' });
}
