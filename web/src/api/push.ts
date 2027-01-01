import { authorized } from './authorized';
import type { Schema } from './generated/contract';
import { problemOf, resultOf, type Result } from './problem';

const TIMEOUT = 20_000;
const timeout = () => AbortSignal.timeout(TIMEOUT);

/** The key with which a browser subscribes. 404: there are no notifications on this server. */
export async function pushKey(): Promise<Result<string>> {
  const { data, problem } = await resultOf(
    authorized.GET('/v1/push/vapid-public-key', { signal: timeout() }),
  );
  return problem === null ? { data: data.public_key, problem } : { data: null, problem };
}

/** Stores where this browser receives notifications, or confirms it. Returns the ID with which it can be deleted. */
export async function storeSubscription(subscription: PushSubscription): Promise<Result<string>> {
  const { endpoint, keys } = subscription.toJSON();
  const { data, problem } = await resultOf(
    authorized.POST('/v1/push/subscriptions', {
      body: {
        endpoint: endpoint ?? '',
        keys: { p256dh: keys?.p256dh ?? '', auth: keys?.auth ?? '' },
      },
      signal: timeout(),
    }),
  );
  return problem === null ? { data: data.id, problem } : { data: null, problem };
}

export const deleteSubscription = (id: string) =>
  problemOf(
    authorized.DELETE('/v1/push/subscriptions/{subscription_id}', {
      params: { path: { subscription_id: id } },
      signal: timeout(),
    }),
  );

/** The profile with the settings of the account, asked at the server: another device may have changed them. */
export const readMe = (): Promise<Result<Schema<'Me'>>> =>
  resultOf(authorized.GET('/v1/me', { signal: timeout() }));

/** Whether notifications say what is in a message, on all devices (FR-082). */
export const quoteMessages = (isQuoted: boolean): Promise<Result<Schema<'Me'>>> =>
  resultOf(
    authorized.PATCH('/v1/me', { body: { push_preview_enabled: isQuoted }, signal: timeout() }),
  );
