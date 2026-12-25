import { api } from './client';
import type { Schema } from './generated/contract';

/** Sends a message; repeating it with the same `client_msg_id` returns the stored one (ADR-0008). */
export const sendMessage = (conversationId: string, draft: Schema<'MessageDraft'>) =>
  api.POST('/v1/conversations/{conversation_id}/messages', {
    params: { path: { conversation_id: conversationId } },
    body: draft,
  });
