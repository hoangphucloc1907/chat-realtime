import { useTranslations } from 'use-intl';
import type { Schema } from '../../api/generated/contract';
import type { Messages } from '../../shared/i18n/messages';
import type { Conversation } from '../../data/inbox';
import { useSession } from '../../data/session';
import { useSenderName } from './names';

type SystemText = keyof Messages['system'];
/** The events of SystemBlock in message.schema.json, and the text when it happened to the user themselves. */
const systemTexts: Record<string, { text: SystemText; toMe?: SystemText }> = {
  group_created: { text: 'groupCreated' },
  member_added: { text: 'memberAdded', toMe: 'addedYou' },
  member_removed: { text: 'memberRemoved', toMe: 'removedYou' },
  member_left: { text: 'memberLeft' },
};

/** The last message in one line. A type that is not known here shows its fallback (FR-049). */
export function useLastMessage() {
  const t = useTranslations('chat');
  const tSystem = useTranslations('system');
  const senderName = useSenderName();
  const current = useSession();
  const me = current.status === 'signedIn' ? current.user.id : '';

  return ({ kind, last_message: message }: Conversation) => {
    if (!message) return '';
    if (message.deleted_at) return t('recalled');
    const block = message.content?.[0];
    if (block?.type === 'system') {
      const { event, actor_id, target_ids } = block as Schema<'SystemBlock'>;
      const known = Object.hasOwn(systemTexts, event) ? systemTexts[event] : undefined;
      if (known === undefined) return message.fallback ?? '';
      const isAboutMe = target_ids?.includes(me) ?? false;
      const key = (isAboutMe ? known.toMe : undefined) ?? known.text;
      return tSystem(key, { who: senderName(actor_id) });
    }
    const text =
      message.type === 'text' && block?.type === 'text'
        ? (block as Schema<'TextBlock'>).text
        : (message.fallback ?? '');
    return kind === 'direct' && message.sender_id !== me
      ? text
      : t('preview', { who: senderName(message.sender_id), text });
  };
}
