import { useEffect, useId, useRef } from 'react';
import { useLocale, useTranslations } from 'use-intl';
import type { Message, MessageReceipts } from '../../api/messages';
import type { Conversation } from '../../data/inbox';
import { useMessageReceipts, type Receipts } from '../../data/receipts';
import { Button } from '../../shared/ui/Button';
import styles from './MessageDetails.module.css';
import { useMessageText } from './messageText';
import { usePictureOf, useSenderName } from './names';
import { Picture } from './Picture';
import { clock } from './timeLabel';

/** Who has received and who has read one message of a group (FR-061). */
export function MessageDetails({
  message,
  conversation,
  receipts,
  onClose,
}: {
  message: Message;
  conversation: Conversation;
  receipts: Receipts | undefined;
  onClose: () => void;
}) {
  const t = useTranslations('messages');
  const locale = useLocale();
  const dialog = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  const textOf = useMessageText(conversation);
  const senderName = useSenderName(conversation);
  const pictureOf = usePictureOf(conversation);
  const { answer, failure, retry } = useMessageReceipts(message, receipts);

  useEffect(() => {
    if (dialog.current?.open === false) dialog.current.showModal();
  }, []);

  return (
    <dialog
      ref={dialog}
      className={styles.dialog}
      aria-labelledby={titleId}
      onClose={onClose}
      // A click beside it closes it, in browsers that know this.
      {...{ closedby: 'any' }}
    >
      <header className={styles.header}>
        <h2 id={titleId}>{t('details')}</h2>
        <button
          type="button"
          className={styles.close}
          aria-label={t('detailsClose')}
          title={t('detailsClose')}
          onClick={() => dialog.current?.close()}
        >
          <svg viewBox="0 0 20 20" aria-hidden="true">
            <path d="m5 5 10 10M15 5 5 15" />
          </svg>
        </button>
      </header>
      <div className={styles.message}>
        <p className={styles.sender}>
          <bdi>{senderName(message.sender_id)}</bdi>{' '}
          <time dateTime={message.created_at}>{clock(message.created_at, locale)}</time>
        </p>
        <p className={styles.text} dir="auto">
          {textOf(message).text}
        </p>
      </div>
      <div role="status">
        {failure === 'missing'
          ? t('detailsMissing')
          : failure === 'failed'
            ? t('detailsFailed')
            : answer === null && (
                <div className={styles.blanks}>
                  <div />
                  <div />
                  <div />
                  <span>{t('detailsLoading')}</span>
                </div>
              )}
      </div>
      {failure === 'failed' && (
        <Button type="button" variant="secondary" onClick={retry}>
          {t('retry')}
        </Button>
      )}
      {answer !== null && <Recipients answer={answer} nameOf={senderName} pictureOf={pictureOf} />}
    </dialog>
  );
}

interface NamesAndPictures {
  nameOf: (id: string) => string;
  pictureOf: (id: string) => string | null | undefined;
}

function Recipients({
  answer: { read_count: count, read_user_ids: read, delivered_user_ids: delivered },
  nameOf,
  pictureOf,
}: {
  answer: MessageReceipts;
} & NamesAndPictures) {
  const t = useTranslations('messages');
  const waiting = delivered?.filter((id) => read?.includes(id) !== true) ?? [];
  return (
    <>
      {count === 0 ? (
        <p>{t('detailsNobody')}</p>
      ) : read === undefined ? (
        <p>{t('readByCount', { count })}</p>
      ) : (
        <People
          title={t('detailsRead', { count })}
          ids={read}
          nameOf={nameOf}
          pictureOf={pictureOf}
        />
      )}
      {waiting.length > 0 && (
        <People
          title={t('detailsDelivered', { count: waiting.length })}
          ids={waiting}
          nameOf={nameOf}
          pictureOf={pictureOf}
        />
      )}
    </>
  );
}

function People({
  title,
  ids,
  nameOf,
  pictureOf,
}: {
  title: string;
  ids: string[];
} & NamesAndPictures) {
  const locale = useLocale();
  const people = ids
    .map((id) => ({ id, name: nameOf(id) }))
    .sort((a, b) => a.name.localeCompare(b.name, locale));
  return (
    <section>
      <h3>{title}</h3>
      <ul className={styles.people}>
        {people.map(({ id, name }) => (
          <li key={id}>
            <Picture name={name} id={id} pictureId={pictureOf(id)} size="small" />
            <bdi className={styles.name}>{name}</bdi>
          </li>
        ))}
      </ul>
    </section>
  );
}
