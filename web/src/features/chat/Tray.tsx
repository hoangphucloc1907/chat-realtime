import { useEffect, useState } from 'react';
import { useTranslations } from 'use-intl';
import type { Chosen } from '../../data/threads';
import { isPicture, type Obstacle } from '../../shared/files';
import { Icon } from '../../shared/ui/Icon';
import { useFileDetail } from './fileSize';
import styles from './Tray.module.css';

const reasons = {
  video: 'notVideo',
  type: 'notType',
  size: 'notSize',
  empty: 'notEmpty',
} as const satisfies Record<Obstacle, string>;

/** What will be sent, above the input, and what cannot be and why. */
export function Tray({ chosen, onRemove }: { chosen: Chosen[]; onRemove: (key: string) => void }) {
  const t = useTranslations('files');
  const found = [...new Set(chosen.flatMap(({ obstacle }) => obstacle ?? []))];
  return (
    <div className={styles.all}>
      {chosen.length > 0 && (
        <ul className={styles.tray} aria-label={t('chosen')}>
          {chosen.map((each) => (
            <Item
              key={each.key}
              chosen={each}
              onRemove={() => {
                onRemove(each.key);
              }}
            />
          ))}
        </ul>
      )}
      {/* There from the beginning, or a screen reader would not read what comes into it. */}
      <div className={styles.why} role="alert">
        {found.map((obstacle) => (
          <p key={obstacle}>{t(reasons[obstacle])}</p>
        ))}
      </div>
    </div>
  );
}

function Item({ chosen, onRemove }: { chosen: Chosen; onRemove: () => void }) {
  const t = useTranslations('files');
  const { sizeOf } = useFileDetail();
  const { file, mime, obstacle, preview } = chosen;
  const [url, setUrl] = useState<string | null | undefined>(undefined);
  useEffect(() => {
    let mine: string | null = null;
    let isOver = false;
    void preview.then((found) => {
      if (isOver) return;
      mine = found && URL.createObjectURL(found.image);
      setUrl(mine);
    });
    return () => {
      isOver = true;
      if (mine !== null) URL.revokeObjectURL(mine);
    };
  }, [preview]);

  const remove = (
    <button
      type="button"
      className={styles.remove}
      aria-label={t('remove', { name: file.name })}
      title={t('remove', { name: file.name })}
      onClick={onRemove}
    >
      <Icon name="close" isSmall />
    </button>
  );
  // Undefined: it takes a moment. Null: the browser cannot show it, but it can be sent all the same.
  if (obstacle === null && isPicture(mime) && url !== null)
    return (
      <li className={styles.picture}>
        {url !== undefined && <img src={url} alt={t('chosenPicture', { name: file.name })} />}
        {remove}
      </li>
    );
  return (
    <li className={styles.file} data-refused={obstacle !== null || undefined}>
      <Icon name={obstacle === null ? (isPicture(mime) ? 'picture' : 'file') : 'warning'} />
      <span className={styles.about}>
        <bdi className={styles.name} title={file.name}>
          {file.name}
        </bdi>{' '}
        <span className={styles.detail}>
          {obstacle === null ? sizeOf(file.size) : t('willNotBeSent')}
        </span>
      </span>
      {remove}
    </li>
  );
}
