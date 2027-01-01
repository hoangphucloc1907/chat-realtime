import { useEffect, useState } from 'react';
import { useEngine } from '../../data/engine';
import { usePictureLink } from '../../data/files';
import type { Conversation } from '../../data/inbox';
import styles from './Picture.module.css';

interface PictureProps {
  name: string;
  /** Of the person or the group; decides the colour, so everybody sees the same one (design.md §2). */
  id: string;
  isGroup?: boolean;
  /** `small`: beside a message. `tiny`: somebody who has read it, with one letter. */
  size?: 'large' | 'medium' | 'normal' | 'small' | 'tiny';
  /** The profile picture, if there is one. */
  pictureId?: string | null | undefined;
  /** One that is not stored yet, in its place. */
  url?: string | null;
}

/** The picture of somebody, and until it is there, or if there is none, their initials. The name is always written beside it, so screen readers skip it. */
export function Picture({
  name,
  id,
  isGroup = false,
  size = 'normal',
  pictureId,
  url = null,
}: PictureProps) {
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
      {url !== null ? (
        <img src={url} alt="" />
      ) : (
        pictureId != null && <Stored key={pictureId} id={pictureId} personId={id} />
      )}
    </span>
  );
}

/** Over the initials as soon as its address is known. */
function Stored({ id, personId }: { id: string; personId: string }) {
  const { renewPerson } = useEngine();
  const { url, renew } = usePictureLink(id, 'thumbnail');
  const isGone = url === null;
  useEffect(() => {
    if (isGone) renewPerson(personId, id);
  }, [isGone, renewPerson, personId, id]);
  /** An address that did not load. Once more with another one: it may have expired on the way. */
  const [failed, setFailed] = useState<string | null>(null);
  if (url == null || url === failed) return null;
  return (
    <img
      src={url}
      alt=""
      decoding="async"
      onError={() => {
        if (failed === null) renew();
        setFailed(url);
      }}
    />
  );
}

interface ConversationPictureProps {
  of: Conversation;
  name: string;
  /** Adds a dot. Whoever sets it also says it in words. */
  isOnline?: boolean;
  size?: 'medium' | 'normal';
}

export function ConversationPicture({
  of,
  name,
  isOnline = false,
  size = 'normal',
}: ConversationPictureProps) {
  return (
    <span className={styles.place}>
      <Picture
        name={name}
        id={of.peer?.id ?? of.id}
        isGroup={of.kind === 'group'}
        size={size}
        pictureId={of.peer?.avatar_attachment_id}
      />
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
