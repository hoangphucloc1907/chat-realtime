import type { Conversation } from '../../data/inbox';
import styles from './Picture.module.css';

interface PictureProps {
  name: string;
  /** Of the person or the group; decides the colour, so everybody sees the same one (design.md §2). */
  id: string;
  isGroup?: boolean;
  /** `small`: beside a message. `tiny`: somebody who has read it, with one letter. */
  size?: 'normal' | 'small' | 'tiny';
}

/** Initials in place of a picture. The name is always written beside it, so screen readers skip it. */
export function Picture({ name, id, isGroup = false, size = 'normal' }: PictureProps) {
  // The end of a UUIDv7 is random; its beginning is the time.
  const colour = (parseInt(id.slice(-2), 16) % 8) + 1;
  return (
    <span
      className={isGroup ? styles.group : styles.person}
      data-size={size}
      style={{ background: `var(--person-${String(colour)})` }}
      aria-hidden="true"
    >
      {size === 'tiny' ? Array.from(initials(name, isGroup)).at(-1) : initials(name, isGroup)}
    </span>
  );
}

interface ConversationPictureProps {
  of: Conversation;
  name: string;
  /** Adds a dot. Whoever sets it also says it in words. */
  isOnline?: boolean;
}

export function ConversationPicture({ of, name, isOnline = false }: ConversationPictureProps) {
  return (
    <span className={styles.place}>
      <Picture name={name} id={of.peer?.id ?? of.id} isGroup={of.kind === 'group'} />
      {isOnline && <span className={styles.online} />}
    </span>
  );
}

/** Vietnamese names end with the given name, titles begin with what matters: Trần Bảo Khoa BK, Đà Lạt cuối tuần ĐL. */
function initials(name: string, isGroup: boolean) {
  const words = name.normalize('NFD').replace(/\p{M}/gu, '').split(/\s+/).filter(Boolean);
  return (isGroup ? words.slice(0, 2) : words.slice(-2))
    .map(([first = '']) => first)
    .join('')
    .toUpperCase();
}
