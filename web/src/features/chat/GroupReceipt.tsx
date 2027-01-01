import { useEffect, useState } from 'react';
import { useFormatter, useTranslations } from 'use-intl';
import type { Readers, ReceiptState } from '../../data/receipts';
import styles from './GroupReceipt.module.css';
import { Picture } from './Picture';

/** design.md, "Readers". */
const MOST_PICTURES = 5;

/**
 * Under the last own message in a group: its state (FR-060) and who has read it so far (BR-015). One button the whole time,
 * so that the focus stays when the last reader arrives.
 */
export function GroupReceipt({
  state,
  readers: { count, ids },
  nameOf,
  pictureOf,
  onDetails,
}: {
  state: ReceiptState;
  readers: Readers;
  nameOf: (id: string) => string;
  pictureOf: (id: string) => string | null | undefined;
  onDetails: () => void;
}) {
  const t = useTranslations('messages');
  const format = useFormatter();
  const [areNamesShown, showNames] = useState(false);
  useEffect(() => {
    if (!areNamesShown) return;
    // The names may cover a message (WCAG 1.4.13).
    const hide = ({ key }: KeyboardEvent) => {
      if (key === 'Escape') showNames(false);
    };
    document.addEventListener('keydown', hide);
    return () => {
      document.removeEventListener('keydown', hide);
    };
  }, [areNamesShown]);

  const hasReaders = state !== 'read' && count > 0;
  const people = hasReaders ? (ids ?? []).map((id) => ({ id, name: nameOf(id) })) : [];
  const names =
    people.length > 0 ? t('readBy', { name: format.list(people.map(({ name }) => name)) }) : null;
  // In a large group nearly never everybody has received it, so there the number replaces the state (RV-005).
  const text =
    state === 'read'
      ? t('readByAll')
      : hasReaders && ids === null
        ? t('readByCount', { count })
        : t(state);
  return (
    <button
      type="button"
      className={styles.receipt}
      aria-haspopup="dialog"
      aria-label={
        names === null ? undefined : t('stateAndReaders', { state: text, readers: names })
      }
      onClick={() => {
        showNames(false);
        onDetails();
      }}
      onPointerEnter={({ pointerType }) => {
        if (pointerType === 'mouse') showNames(true);
      }}
      onPointerLeave={() => {
        showNames(false);
      }}
      onFocus={({ currentTarget }) => {
        if (currentTarget.matches(':focus-visible')) showNames(true);
      }}
      onBlur={() => {
        showNames(false);
      }}
    >
      <span>{text}</span>
      {people.length > 0 && (
        <span className={styles.pictures}>
          {people.slice(0, MOST_PICTURES).map(({ id, name }) => (
            <Picture key={id} name={name} id={id} pictureId={pictureOf(id)} size="tiny" />
          ))}
          {count > MOST_PICTURES && <span>+{count - MOST_PICTURES}</span>}
        </span>
      )}
      {names !== null && areNamesShown && (
        <span className={styles.names} dir="auto">
          {names}
        </span>
      )}
    </button>
  );
}
