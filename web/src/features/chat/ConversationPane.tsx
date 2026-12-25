import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { useTranslations } from 'use-intl';
import { useConversation, useInbox } from '../../data/inbox';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import { LoadFailed } from './ConversationList';
import styles from './ConversationPane.module.css';
import { FindPerson } from './FindPerson';
import { useConversationName } from './names';
import { ConversationPicture } from './Picture';

/** Beside the list while no conversation is open. */
export function StartPane() {
  const t = useTranslations('chat');
  const { all, listed, next } = useInbox();
  const isEmpty = all !== null && listed.length === 0 && next === null;
  // Stays until the user leaves it: a conversation that arrives must not take the form away while they type.
  const [isFirstUse, setFirstUse] = useState(isEmpty);
  if (isEmpty && !isFirstUse) setFirstUse(true);

  if (isFirstUse) return <FindPerson isFirst />;
  if (all === null) return null;
  return (
    <div className={styles.notice}>
      <ScreenTitle>{t('choose')}</ScreenTitle>
    </div>
  );
}

export function NewPane() {
  return (
    <>
      <div className={styles.bar}>
        <Back />
      </div>
      <FindPerson />
    </>
  );
}

/** One conversation. Its messages and the composer come with part 2 of STORY-0315. */
export function ConversationPane() {
  const { conversationId = '' } = useParams();
  const t = useTranslations('chat');
  const { conversation, isSearching, problem, load } = useConversation(conversationId);
  const nameOf = useConversationName();

  if (conversation === undefined) {
    return (
      <>
        <div className={styles.bar}>
          <Back />
        </div>
        {isSearching ? (
          <div className={styles.searching}>
            {problem === null ? <p role="status">{t('loading')}</p> : <LoadFailed retry={load} />}
          </div>
        ) : (
          <div className={styles.notice}>
            <ScreenTitle>{t('notHereTitle')}</ScreenTitle>
            <p>{t('notHere')}</p>
          </div>
        )}
      </>
    );
  }

  const name = nameOf(conversation);
  const { peer, member_count: count } = conversation;
  const detail = peer?.username ? `@${peer.username}` : count && t('memberCount', { count });
  return (
    <>
      <header className={styles.header}>
        <Back />
        <ConversationPicture of={conversation} name={name} />
        <div className={styles.title}>
          <ScreenTitle key={conversation.id}>{name}</ScreenTitle>
          {(conversation.kind === 'group' || peer?.username) && (
            <p className={styles.detail}>{detail}</p>
          )}
        </div>
      </header>
      <p className={styles.notice}>{t('messagesHere')}</p>
    </>
  );
}

/** Only where the list is not beside it. */
function Back() {
  const t = useTranslations('chat');
  return (
    <Link to="/" className={styles.back} aria-label={t('back')} title={t('back')}>
      <svg className={styles.icon} viewBox="0 0 20 20" aria-hidden="true">
        <path d="M12.5 4 6.5 10l6 6" />
      </svg>
    </Link>
  );
}
