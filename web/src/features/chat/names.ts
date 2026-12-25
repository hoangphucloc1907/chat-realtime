import { useTranslations } from 'use-intl';
import type { Conversation } from '../../data/inbox';
import { useSession } from '../../data/session';

/** What the user calls a conversation: the name of the group or of the other person. */
export function useConversationName() {
  const t = useTranslations('chat');
  return ({ title, peer }: Conversation) =>
    (peer?.deleted ? t('deletedUser') : (peer?.display_name ?? title)) ?? '';
}

/**
 * Who sent a message or changed a group. The members of a group have no names here until
 * GET /v1/conversations/{id}/members exists (STORY-0204): this is the only place to add them.
 */
export function useSenderName() {
  const t = useTranslations('chat');
  const current = useSession();
  const me = current.status === 'signedIn' ? current.user.id : null;
  return (senderId: string | null | undefined) => (senderId === me ? t('you') : t('member'));
}
