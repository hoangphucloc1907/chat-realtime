import { useState, type ReactNode } from 'react';
import { useLocale, useTranslations } from 'use-intl';
import type { FileInfo } from '../../api/files';
import { download, usePictureLink, usePreviewOf } from '../../data/files';
import { useProblemText } from '../../data/problemText';
import type { Outgoing } from '../../data/threads';
import { isPicture } from '../../shared/files';
import { Icon } from '../../shared/ui/Icon';
import { useFileDetail } from './fileSize';
import { frameOf, styleOf } from './frame';
import styles from './MessageFile.module.css';
import { clock } from './timeLabel';

/** What the server no longer has, or has refused: there is nothing to open. */
export const isGone = ({ status }: FileInfo) => status === 'deleted' || status === 'rejected';

interface FileProps {
  info: FileInfo;
  caption: ReactNode;
  isMine: boolean;
  /** The name of the sender. */
  who: string;
  at: string;
  /** The `client_msg_id`: of an own picture there may be a copy in this browser. */
  previewKey: string | null;
  /** Shows all of the picture. */
  onOpen: () => void;
}

/** The picture or the file of a message, which is the bubble itself, with its caption in the same one. */
export function MessageFile(props: FileProps) {
  const t = useTranslations('files');
  const { info, caption, isMine } = props;
  if (isGone(info))
    return (
      <div className={styles.gone} data-mine={isMine || undefined}>
        <p>{t('gone')}</p>
        {caption !== null && <div>{caption}</div>}
      </div>
    );
  return isPicture(info.mime) ? <PictureBubble {...props} /> : <FileBubble {...props} />;
}

function PictureBubble({ info, caption, isMine, who, at, previewKey, onOpen }: FileProps) {
  const t = useTranslations('files');
  const locale = useLocale();
  const isReady = info.status === 'ready';
  const preview = usePreviewOf(previewKey, false);
  const link = usePictureLink(
    isReady && preview === undefined ? info.id : null,
    info.has_thumbnail === true ? 'thumbnail' : 'original',
  );
  const url = preview ?? link.url;
  const [failed, setFailed] = useState<string | null>(null);
  const [hasRenewed, setRenewed] = useState(false);
  const frame = frameOf(info.width, info.height);
  const isMoving = info.mime === 'image/gif';
  const time = clock(at, locale);
  const name = isMine
    ? t(isMoving ? 'openOwnMoving' : 'openOwn', { time })
    : t(isMoving ? 'openMoving' : 'open', { name: who, time });
  const hasFailed = url === null || (url !== undefined && url === failed);

  return (
    <div
      className={styles.picture}
      data-mine={isMine || undefined}
      data-small={frame.isSmall || undefined}
      style={styleOf(frame)}
    >
      {!isReady && preview === undefined ? (
        <div className={styles.frame} role="img" aria-label={t('processingLabel')}>
          <span>{t('processing')}</span>
        </div>
      ) : (
        <button
          type="button"
          className={styles.frame}
          // The file is not ready yet, and its copy here is all there is.
          aria-disabled={!isReady || undefined}
          aria-label={hasFailed ? t('loadAgain') : name}
          aria-haspopup={hasFailed ? undefined : 'dialog'}
          onClick={() => {
            if (hasFailed) {
              setFailed(null);
              link.renew();
            } else if (isReady) onOpen();
          }}
        >
          {hasFailed ? (
            <span>{t('loadAgain')}</span>
          ) : (
            url !== undefined && (
              <img
                src={url}
                alt=""
                decoding="async"
                onError={() => {
                  // The link may have expired on the way.
                  if (hasRenewed) setFailed(url);
                  else {
                    setRenewed(true);
                    link.renew();
                  }
                }}
              />
            )
          )}
          {isMoving && !hasFailed && <span className={styles.tag}>GIF</span>}
        </button>
      )}
      {caption !== null && <div className={styles.caption}>{caption}</div>}
    </div>
  );
}

function FileBubble({ info, caption, isMine }: FileProps) {
  const t = useTranslations('files');
  const textOf = useProblemText();
  const { detailOf } = useFileDetail();
  const [state, setState] = useState<'idle' | 'running' | { problem: string }>('idle');
  const name = info.name ?? '';
  const isReady = info.status === 'ready';
  const details = [detailOf(name, info.mime, info.size_bytes)];
  // Nobody has to be warned of what they have sent themselves (OQ-015).
  if (!isMine && info.scan_status === 'not_scanned') details.push(t('notScanned'));

  async function save() {
    if (state === 'running' || !isReady) return;
    setState('running');
    const problem = await download(info.id);
    setState(problem === null ? 'idle' : { problem: textOf(problem) });
  }

  return (
    <div className={styles.file} data-mine={isMine || undefined}>
      <button
        type="button"
        className={styles.save}
        aria-disabled={!isReady || state === 'running' || undefined}
        title={name}
        onClick={() => void save()}
      >
        <Icon name="file" />
        <span className={styles.about}>
          <span className={styles.spoken}>{t('download')} </span>
          <bdi className={styles.name}>{name}</bdi>{' '}
          <span className={styles.detail}>{details.join(' · ')}</span>
        </span>
        {isReady && <Icon name="download" />}
      </button>
      {typeof state === 'object' && (
        <p className={styles.problem} role="alert">
          {t('downloadFailed')} {state.problem}
        </p>
      )}
      {caption !== null && <div className={styles.caption}>{caption}</div>}
    </div>
  );
}

/** The same on its way to the server: nothing to open or to save yet. */
export function OutgoingFile({
  outgoing: { clientMsgId, state },
  file,
  caption,
}: {
  outgoing: Outgoing;
  file: NonNullable<Outgoing['file']>;
  caption: ReactNode;
}) {
  const t = useTranslations('files');
  const { detailOf } = useFileDetail();
  const preview = usePreviewOf(clientMsgId, true);
  if (isPicture(file.mime))
    return (
      <div
        className={styles.picture}
        data-mine
        data-state={state}
        style={styleOf(frameOf(file.width, file.height))}
      >
        <div className={styles.frame} role="img" aria-label={t('ownPicture')}>
          {preview === undefined ? <Icon name="picture" /> : <img src={preview} alt="" />}
        </div>
        {caption !== null && <div className={styles.caption}>{caption}</div>}
      </div>
    );
  return (
    <div className={styles.file} data-mine data-state={state}>
      <div className={styles.save}>
        <Icon name={state === 'failed' ? 'warning' : 'file'} />
        <span className={styles.about}>
          <bdi className={styles.name} title={file.name}>
            {file.name}
          </bdi>{' '}
          <span className={styles.detail}>{detailOf(file.name, file.mime, file.size)}</span>
        </span>
      </div>
      {caption !== null && <div className={styles.caption}>{caption}</div>}
    </div>
  );
}
