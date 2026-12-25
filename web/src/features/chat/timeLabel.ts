const DAY = 24 * 60 * 60 * 1000;

/** When something happened, as short as it is still clear: 09:48, yesterday, Monday, Feb 3, 2025. `today` is the last midnight. */
export function timeLabel(iso: string, today: number, locale: string, yesterday: string) {
  const time = new Date(iso);
  // Rounded, because a day has 23 or 25 hours when the clocks change.
  const days = Math.round((today - new Date(time).setHours(0, 0, 0, 0)) / DAY);
  const format = (options: Intl.DateTimeFormatOptions) =>
    new Intl.DateTimeFormat(locale, options).format(time);
  // The clock of the server may be a little ahead of this one.
  if (days <= 0) return format({ hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });
  if (days === 1) return yesterday;
  return days < 7 ? format({ weekday: 'long' }) : format({ dateStyle: 'medium' });
}
