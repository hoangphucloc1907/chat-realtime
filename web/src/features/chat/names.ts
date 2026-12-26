import { useTranslations } from 'use-intl';
import type { Conversation } from '../../data/inbox';
import { usePeople } from '../../data/people';
import { useSession } from '../../data/session';
import { useThreads } from '../../data/threads';

/** What the user calls a conversation: the name of the group or of the other person. */
export function useConversationName() {
  const t = useTranslations('chat');
  return ({ title, peer }: Conversation) =>
    (peer?.deleted ? t('deletedUser') : (peer?.display_name ?? title)) ?? '';
}

/**
 * Who sent a message or changed a group. Somebody whose name is not known here has left the group (interim value of
 * OQ-035), unless its members have not been read yet: the list of conversations does not ask for those of every group.
 */
export function useSenderName({ id, peer, me, head }: Conversation) {
  const t = useTranslations('chat');
  const tSystem = useTranslations('system');
  const { known, versions } = usePeople(useThreads().people);
  const myId = useMyId();
  const hasMembers = me.left_at_seq != null || (versions.get(id) ?? -1) >= head.membership_version;

  /** `isInside`: in the middle of a sentence, where a description has no capital letter. */
  return (userId: string | null | undefined, isInside = false) => {
    if (userId === myId) return t('you');
    const person = userId == null ? undefined : peer?.id === userId ? peer : known.get(userId);
    if (person !== undefined) return person.deleted ? t('deletedUser') : person.display_name;
    if (isInside) return hasMembers ? tSystem('someoneBefore') : tSystem('someone');
    return hasMembers ? t('formerMember') : t('member');
  };
}

export function useMyId() {
  const current = useSession();
  return current.status === 'signedIn' ? current.user.id : '';
}
