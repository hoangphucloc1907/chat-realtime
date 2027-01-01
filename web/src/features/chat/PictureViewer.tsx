import { useEffect, useRef, useState } from 'react';
import { useLocale, useTranslations } from 'use-intl';
import type { FileInfo } from '../../api/files';
import { download, usePictureLink } from '../../data/files';
import { Icon, type IconName } from '../../shared/ui/Icon';
import { useToday } from '../../shared/useToday';
import styles from './PictureViewer.module.css';
import { clock, dayLabel } from './timeLabel';

const isStill = () => matchMedia('(prefers-reduced-motion: reduce)').matches;

/** One picture on a dark ground, in both themes, with all of it in sight or in its actual size. */
export function PictureViewer({
  info,
  who,
  at,
  caption,
  onClose,
}: {
  info: FileInfo;
  who: string;
  at: string;
  caption: string;
  onClose: () => void;
}) {
  const t = useTranslations('files');
  const tMessages = useTranslations('messages');
  const locale = useLocale();
  const today = useToday();
  const dialog = useRef<HTMLDialogElement>(null);
  const shut = useRef<HTMLButtonElement>(null);
  const isMoving = info.mime === 'image/gif';
  const [isPlaying, setPlaying] = useState(() => isMoving && !isStill());
  const [isActualSize, setActualSize] = useState(false);
  const [loaded, setLoaded] = useState<string | null>(null);
  const [failed, setFailed] = useState<string | null>(null);
  const [hasRenewed, setRenewed] = useState(false);
  const [hasDownloadFailed, setDownloadFailed] = useState(false);
  const small = usePictureLink(info.has_thumbnail === true ? info.id : null, 'thumbnail');
  const isWanted = !isMoving || isPlaying;
  const large = usePictureLink(isWanted ? info.id : null, 'original');

  useEffect(() => {
    if (dialog.current?.open === false) dialog.current.showModal();
    shut.current?.focus();
  }, []);

  const hasFailed = isWanted && (large.url === null || (large.url != null && large.url === failed));
  // The small one has the same shape, so it can stand there until the large one has come.
  const url = isWanted && loaded !== null && loaded === large.url ? loaded : small.url;
  const day = dayLabel(
    new Date(at).setHours(0, 0, 0, 0),
    today,
    locale,
    tMessages('today'),
    tMessages('yesterday'),
  );
  const alt = t('pictureBy', { name: who, time: clock(at, locale) });
  const { width, height } = info;

  return (
    <dialog ref={dialog} className={styles.viewer} aria-label={t('viewer')} onClose={onClose}>
      <header className={styles.header}>
        <div className={styles.about}>
          <bdi className={styles.who}>{who}</bdi>
          <p className={styles.time}>
            <time dateTime={at}>
              {day}, {clock(at, locale)}
            </time>
          </p>
        </div>
        {isMoving && (
          <Tool
            icon={isPlaying ? 'pause' : 'play'}
            label={t(isPlaying ? 'pause' : 'play')}
            onClick={() => {
              setPlaying(!isPlaying);
            }}
          />
        )}
        <Tool
          icon="zoom"
          label={t('actualSize')}
          isPressed={isActualSize}
          onClick={() => {
            setActualSize(!isActualSize);
          }}
        />
        <Tool
          icon="download"
          label={t('downloadPicture')}
          onClick={() => {
            setDownloadFailed(false);
            void download(info.id).then((problem) => {
              setDownloadFailed(problem !== null);
            });
          }}
        />
        <button
          ref={shut}
          type="button"
          className={styles.tool}
          aria-label={t('close')}
          title={t('close')}
          onClick={() => dialog.current?.close()}
        >
          <Icon name="close" />
        </button>
      </header>
      <figure
        className={styles.figure}
        data-actual={isActualSize || undefined}
        // eslint-disable-next-line jsx-a11y-x/no-noninteractive-tabindex -- Scrolling with the keyboard needs the focus.
        tabIndex={isActualSize ? 0 : undefined}
        aria-label={isActualSize ? alt : undefined}
      >
        {url != null && (
          <img
            src={url}
            alt={alt}
            // Of the large one, also while the small one stands there.
            style={width != null && height != null ? { width, height } : undefined}
          />
        )}
        {isWanted && large.url != null && loaded !== large.url && !hasFailed && (
          <img
            className={styles.loading}
            src={large.url}
            alt=""
            onLoad={({ currentTarget }) => {
              setLoaded(currentTarget.getAttribute('src'));
            }}
            onError={() => {
              if (hasRenewed) setFailed(large.url ?? null);
              else {
                setRenewed(true);
                large.renew();
              }
            }}
          />
        )}
      </figure>
      <div className={styles.below}>
        {caption !== '' && <p dir="auto">{caption}</p>}
        <p role="status">
          {hasDownloadFailed ? t('downloadFailed') : hasFailed ? t('loadFailed') : null}
        </p>
      </div>
    </dialog>
  );
}

function Tool({
  icon,
  label,
  isPressed,
  onClick,
}: {
  icon: IconName;
  label: string;
  isPressed?: boolean;
  onClick: () => void;
}) {
  return (
    <button
      type="button"
      className={styles.tool}
      aria-label={label}
      aria-pressed={isPressed}
      title={label}
      onClick={onClick}
    >
      <Icon name={icon} />
    </button>
  );
}
