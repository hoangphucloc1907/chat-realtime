import { useFormatter, useTranslations } from 'use-intl';
import { kindOf } from '../../shared/files';

const KB = 1024;

/** PDF · 2.4 MB */
export function useFileDetail() {
  const t = useTranslations('files');
  const format = useFormatter();
  const sizeOf = (bytes: number) => {
    const isSmall = bytes < 1000 * KB;
    const size = bytes / (isSmall ? KB : KB * KB);
    const number = format.number(Math.max(size, 1), { maximumFractionDigits: isSmall ? 0 : 1 });
    return isSmall ? t('kilobytes', { number }) : t('megabytes', { number });
  };
  const detailOf = (name: string, mime: string | undefined, size: number | undefined) =>
    [kindOf(name, mime), size === undefined ? '' : sizeOf(size)].filter(Boolean).join(' · ');
  return { sizeOf, detailOf };
}
