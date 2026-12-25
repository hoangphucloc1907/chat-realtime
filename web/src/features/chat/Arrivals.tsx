import { useTranslations } from 'use-intl';
import type { Message } from '../../api/messages';
import type { Conversation } from '../../data/inbox';
import styles from './Arrivals.module.css';
import { useMessageText } from './messageText';
import { useMyId, useSenderName } from './names';

/**
 * Tells a screen reader what others write while the conversation is open, but not history that is loaded, and that a
 * message could not be sent.
 There from the beginning: a region that comes together with its text is not read out.
 */
export function Arrivals({
  conversation,
  messages,
  after,
  hasFailed,
}: {
  conversation: Conversation;
  messages: Message[];
  /** The last seq when the conversation was opened; null until its messages are here. */
  after: number | null;
  hasFailed: boolean;
}) {
  const t = useTranslations('chat');
  const tMessages = useTranslations('messages');
  const senderName = useSenderName(conversation);
  const textOf = useMessageText(conversation);
  const myId = useMyId();
  const arrived = messages.filter(
    ({ seq, sender_id: sender }) => after !== null && seq > after && sender !== myId,
  );
  return (
    <div className={styles.arrivals} aria-live="polite">
      {arrived.slice(-5).map((message) => {
        const { kind, text } = textOf(message);
        return (
          <p key={message.id}>
            {kind === 'text' ? t('preview', { who: senderName(message.sender_id), text }) : text}
          </p>
        );
      })}
      {hasFailed && <p>{tMessages('failed')}</p>}
    </div>
  );
}
