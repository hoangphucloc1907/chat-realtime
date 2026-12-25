import { authorized } from './authorized';
import { resultOf } from './problem';

/** A ticket for one WebSocket, valid for 30 s (ADR-0013). */
export const requestTicket = () =>
  resultOf(authorized.POST('/v1/realtime/tickets', { signal: AbortSignal.timeout(10_000) }));
