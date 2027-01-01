import { useLocale, useTranslations } from 'use-intl';
import type { Schema } from '../../api/generated/contract';
import type { Message } from '../../api/messages';
import type { Conversation } from '../../data/inbox';
import type { FileInfo } from '../../api/files';
import { isPicture } from '../../shared/files';
import type { Messages } from '../../shared/i18n/messages';
import { isGone } from './MessageFile';
import type { IconName } from '../../shared/ui/Icon';
import { useMyId, useSenderName } from './names';

type SystemText = keyof Messages['system'];
interface EventText {
  text: SystemText;
  /** When it happened to the user themselves. */
  toMe?: SystemText;
}

/** The events of SystemBlock in message.schema.json. */
const eventTexts: Record<string, EventText> = {
  group_created: { text: 'groupCreated' },
  member_added: { text: 'memberAdded', toMe: 'addedYou' },
  member_removed: { text: 'memberRemoved', toMe: 'removedYou' },
  member_left: { text: 'memberLeft' },
  owner_transferred: { text: 'ownerTransferred', toMe: 'ownerTransferredToYou' },
};
/** `role_changed` by the new role. */
const roleTexts: Record<string, EventText> = {
  admin: { text: 'madeAdmin', toMe: 'madeYouAdmin' },
  member: { text: 'madeMember', toMe: 'madeYouMember' },
};
/** The plain text that every message brings (ADR-0015); null when it is missing or not as in the contract. */
export function fallbackOf({ fallback }: Message): string | null {
  const given: unknown = fallback;
  return typeof given === 'string' && given !== '' ? given : null;
}

/** So many people are named, the others are counted. */
const MOST_NAMES = 3;

const find = (texts: Record<string, EventText>, key: unknown) =>
  typeof key === 'string' && Object.hasOwn(texts, key) ? texts[key] : undefined;

export interface MessageText {
  /** `event`: something that happened in the group, not what somebody wrote. */
  kind: 'text' | 'event' | 'recalled';
  /** What somebody wrote, so addresses in it become links. Not the fallback, which is plain text (FR-049). */
  hasLinks?: boolean;
  /** With a file what it is, and its caption. */
  text: string;
  file?: { info: FileInfo; label: string; caption: string };
}

/**
 * What a message says, in the language of the user. A type or block that is not known here, or that is not as in the
 * contract, shows the fallback (FR-049): never an error and never nothing.
 */
export function useMessageText(conversation: Conversation) {
  const t = useTranslations('chat');
  const tFiles = useTranslations('files');
  const tSystem = useTranslations('system');
  const locale = useLocale();
  const senderName = useSenderName(conversation);
  const myId = useMyId();

  function names(ids: string[]) {
    const named = ids.slice(0, ids.length > MOST_NAMES ? MOST_NAMES - 1 : MOST_NAMES);
    const others = ids.length - named.length;
    return new Intl.ListFormat(locale, { type: 'conjunction' }).format([
      ...named.map((id) => senderName(id, true)),
      ...(others > 0 ? [tSystem('others', { count: others })] : []),
    ]);
  }

  return (message: Message): MessageText => {
    if (message.deleted_at) return { kind: 'recalled', text: t('recalled') };
    const fallback = fallbackOf(message) ?? t('unsupported');
    const block = message.content?.[0];
    if (block?.type === 'system') {
      const { event, actor_id, target_ids, data } = block as Schema<'SystemBlock'>;
      const targets = Array.isArray(target_ids) ? target_ids : [];
      const known =
        event === 'role_changed'
          ? find(roleTexts, (data as { role?: unknown } | undefined)?.role)
          : find(eventTexts, event);
      // Those with a text about the user are about people, so they need somebody to name.
      if (known === undefined || (known.toMe !== undefined && targets.length === 0))
        return { kind: 'event', text: fallback };
      const key = (targets.includes(myId) ? known.toMe : undefined) ?? known.text;
      const text = tSystem(key, { who: senderName(actor_id), whom: names(targets) });
      return { kind: 'event', text };
    }
    if (message.type === 'text' && block?.type === 'text') {
      const { text } = block as { text?: unknown };
      if (typeof text === 'string') return { kind: 'text', text, hasLinks: true };
    }
    const info = message.attachments?.[0];
    if (block?.type === 'attachment' && typeof info?.status === 'string') {
      const second = message.content?.find(({ type }) => type === 'text') as
        { text?: unknown } | undefined;
      const caption = typeof second?.text === 'string' ? second.text : '';
      const name = isPicture(info.mime) ? tFiles('picture') : info.name;
      const label = isGone(info) ? tFiles('gone') : (name ?? fallback);
      const text = caption === '' ? label : t('preview', { who: label, text: caption });
      return { kind: 'text', text, file: { info, label, caption } };
    }
    return { kind: message.type.startsWith('system.') ? 'event' : 'text', text: fallback };
  };
}

/** The last message in one line for the list; of a file its name, and `icon` says what it is. */
export function usePreview(conversation: Conversation) {
  const t = useTranslations('chat');
  const senderName = useSenderName(conversation);
  const textOf = useMessageText(conversation);
  const myId = useMyId();
  const { kind: conversationKind, last_message: message } = conversation;

  if (!message) return { text: '', icon: null };
  const { kind, text: whole, file } = textOf(message);
  const text = file?.label ?? whole;
  const icon: IconName | null =
    file === undefined || isGone(file.info) ? null : isPicture(file.info.mime) ? 'picture' : 'file';
  const isClear = kind !== 'text' || (conversationKind === 'direct' && message.sender_id !== myId);
  return {
    text: isClear ? text : t('preview', { who: senderName(message.sender_id), text }),
    icon,
  };
}
