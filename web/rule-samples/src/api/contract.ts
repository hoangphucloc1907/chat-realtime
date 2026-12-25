// A client that does not follow the contract does not compile (STORY-0006).
import { api } from '../../../src/api/client';
import type { Schema } from '../../../src/api/generated/contract';
import { sendMessage } from '../../../src/api/messages';

export async function send(content: Schema<'MessageDraft'>['content']) {
  const { data } = await sendMessage('a', { client_msg_id: 'b', type: 'text', content });
  await sendMessage('a', { client_msg_id: 'b', type: 'text' }); // expect: TS2345
  await sendMessage('a', { client_msg_id: 'b', type: 'audio', content }); // expect: TS2322
  // expect-next: TS2353
  await sendMessage('a', { client_msg_id: 'b', type: 'text', content, reply_to: 1 });
  await api.GET('/v1/conversation', {}); // expect: TS2345
  return data?.sequence; // expect: TS2339, @typescript-eslint/no-unsafe-return
}

export function receive(frame: Schema<'ServerFrame'>): string {
  if (frame.type === 'message.new') return `${frame.data.message.created_at} ${frame.ts}`;
  if (frame.type === 'pong') return frame.data.message; // expect: TS2339
  return frame.type === 'message.gone' ? '' : frame.id; // expect: TS2367
}
