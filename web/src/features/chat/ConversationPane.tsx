import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { useTranslations } from 'use-intl';
import { useConversation, useInbox, useIsOffline, type Conversation } from '../../data/inbox';
import { usePresence } from '../../data/presence';
import { push } from '../../data/push';
import { useThread } from '../../data/threads';
import { BackToList } from '../../shared/ui/BackToList';
import { Button, ButtonLink } from '../../shared/ui/Button';
import { Icon } from '../../shared/ui/Icon';
import { ScreenTitle } from '../../shared/ui/ScreenTitle';
import { LoadFailed } from './ConversationList';
import styles from './ConversationPane.module.css';
import { Arrivals } from './Arrivals';
import { useChosenFiles } from './chosenFiles';
import { Composer } from './Composer';
import { DropTarget } from './DropTarget';
import { FindPerson } from './FindPerson';
import { MessageList } from './MessageList';
import { useConversationName } from './names';
import { usePanel } from './panels';
import { ConversationPicture } from './Picture';
import { usePresenceText } from './presenceText';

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
      <p>{t('orNew')}</p>
      <div>
        <ButtonLink to="/new">{t('new')}</ButtonLink>
      </div>
    </div>
  );
}

export function NewPane() {
  return (
    <>
      <div className={styles.bar}>
        <BackToList />
      </div>
      <FindPerson />
    </>
  );
}

/** One conversation: who it is with, its messages and the composer. */
export function ConversationPane() {
  const { conversationId = '' } = useParams();
  const t = useTranslations('chat');
  const { conversation, isSearching, hasFailed, retry } = useConversation(conversationId);

  if (conversation === undefined && !isSearching) return <NotHere />;
  if (conversation === undefined) {
    return (
      <>
        <div className={styles.bar}>
          <BackToList />
        </div>
        <div className={styles.searching}>
          {hasFailed ? <LoadFailed retry={retry} /> : <p role="status">{t('loading')}</p>}
        </div>
      </>
    );
  }

  // A new one for each conversation, so that nothing of one is ever shown in another.
  return <OpenConversation key={conversation.id} conversation={conversation} />;
}

function OpenConversation({ conversation: listed }: { conversation: Conversation }) {
  const t = useTranslations('chat');
  const tMessages = useTranslations('messages');
  const {
    conversation,
    thread,
    isStoreRead,
    messages,
    outgoing,
    ends,
    hasOlder,
    older,
    isApart,
    newer,
    below,
    latest,
    list,
    line,
    isEndChosen,
    problem,
    openedAt,
    unread,
    visit,
    receipts,
  } = useThread(listed);
  const isOffline = useIsOffline();
  const files = useChosenFiles(thread);
  const name = useConversationName()(conversation);
  const { kind, peer, member_count: count, me } = conversation;
  const presence = usePresenceText()(usePresence(peer?.id ?? null));
  const tMuting = useTranslations('muting');
  const { linkTo } = usePanel();
  const username = peer?.username ? `@${peer.username}` : null;

  // Nobody has access any more, for example because the last member has left the group (BR-007).
  if (problem?.code === 'not_found') return <NotHere />;

  return (
    <DropTarget
      className={styles.conversation}
      name={name}
      onFiles={me.left_at_seq == null ? files.add : null}
    >
      <header className={styles.header}>
        <div className={styles.inner}>
          <BackToList />
          <div className={styles.about}>
            <ConversationPicture of={conversation} name={name} />
            <div className={styles.title}>
              <ScreenTitle>{name}</ScreenTitle>
              {kind === 'group' ? (
                <p className={styles.detail}>{count && t('memberCount', { count })}</p>
              ) : (
                (username ?? presence) !== null && (
                  <p className={styles.person}>
                    {username !== null && <span className={styles.username}>{username}</span>}
                    {presence !== null && (
                      <span className={styles.presence}>
                        {username !== null && <span className={styles.dot}>{' · '}</span>}
                        <span>{presence}</span>
                      </span>
                    )}
                  </p>
                )
              )}
            </div>
            {/* Over all of it, so that the name stays a heading. Somebody who has left has nothing to set there. */}
            {me.left_at_seq == null && (
              <Link
                {...linkTo('details')}
                className={styles.details}
                aria-label={`${tMuting(kind === 'group' ? 'detailsGroup' : 'details')}: ${name}`}
              >
                <Icon name="next" />
              </Link>
            )}
          </div>
        </div>
      </header>
      {/* There from the beginning, so that a screen reader reads what comes into it. */}
      <p className={styles.offline} role="status">
        {isOffline && <span className={styles.inner}>{tMessages('offline')}</span>}
      </p>
      {messages === null && outgoing.length === 0 ? (
        line === 'idle' && !isStoreRead ? (
          <div />
        ) : line === 'loading' || (line !== 'failed' && problem === null) ? (
          <div className={styles.blanks} role="status">
            {[1, 2, 3, 4, 5].map((bubble) => (
              <div key={bubble} />
            ))}
            <span>{tMessages('loading')}</span>
          </div>
        ) : (
          <div className={styles.searching}>
            {line === 'failed' ? (
              <>
                <p role="alert">{tMessages('lineFailed')}</p>
                <Button type="button" variant="secondary" onClick={() => void thread.loadLine()}>
                  {tMessages('retry')}
                </Button>
              </>
            ) : (
              <>
                <p role="alert">{tMessages('loadFailed')}</p>
                <Button type="button" variant="secondary" onClick={() => void thread.load()}>
                  {tMessages('retry')}
                </Button>
              </>
            )}
          </div>
        )
      ) : messages?.length === 0 && outgoing.length === 0 ? (
        <p className={styles.notice}>{tMessages('empty')}</p>
      ) : (
        <MessageList
          conversation={conversation}
          thread={thread}
          files={files}
          messages={messages ?? []}
          outgoing={outgoing}
          hasOlder={hasOlder}
          older={older}
          isApart={isApart}
          newer={newer}
          below={below}
          list={list}
          isEndChosen={isEndChosen}
          ends={ends}
          unread={unread}
          visit={visit}
          hasFailed={problem !== null}
          receipts={receipts}
        />
      )}
      <div className={styles.below}>
        <Arrivals
          conversation={conversation}
          messages={latest ?? []}
          after={openedAt}
          hasFailed={outgoing.some(({ state }) => state === 'failed')}
        />
        <div className={styles.inner}>
          <div className={styles.status} role="status">
            {messages !== null && problem !== null && !isOffline && tMessages('updateFailed')}
            {/* The new message is on screen, the ones before it are not. */}
            {messages === null && outgoing.length > 0 && problem !== null && (
              <>
                {tMessages('loadFailed')}{' '}
                <Button type="button" variant="secondary" onClick={() => void thread.load()}>
                  {tMessages('retry')}
                </Button>
              </>
            )}
          </div>
          {me.left_at_seq == null ? (
            <Composer
              thread={thread}
              files={files}
              label={kind === 'group' ? tMessages('writeToGroup') : tMessages('write', { name })}
              onSent={() => {
                push.wrote({ name, isGroup: kind === 'group' });
              }}
            />
          ) : (
            <p className={styles.left}>{tMessages('left')}</p>
          )}
        </div>
      </div>
    </DropTarget>
  );
}

function NotHere() {
  const t = useTranslations('chat');
  return (
    <>
      <div className={styles.bar}>
        <BackToList />
      </div>
      <div className={styles.notice}>
        <ScreenTitle>{t('notHereTitle')}</ScreenTitle>
        <p>{t('notHere')}</p>
      </div>
    </>
  );
}
