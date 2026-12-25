import { api } from './client';
import type { paths } from './generated/contract';
import { problemOf } from './problem';

type Body<Path extends '/v1/auth/register' | '/v1/auth/verify-email'> =
  paths[Path]['post']['requestBody']['content']['application/json'];

// Longer than the server waits for the breached password service (3 s). Without a limit a dead connection would keep the
// button busy.
const TIMEOUT_MILLISECONDS = 20_000;
const timeout = () => AbortSignal.timeout(TIMEOUT_MILLISECONDS);

/** Asks for a verification email, also again (FR-001). The answer never says whether the address has an account. */
export const requestVerificationLink = (body: Body<'/v1/auth/register'>) =>
  problemOf(api.POST('/v1/auth/register', { body, signal: timeout() }));

/** Sets password and names with the token of the link and activates the account (FR-002). */
export const completeRegistration = (body: Body<'/v1/auth/verify-email'>) =>
  problemOf(api.POST('/v1/auth/verify-email', { body, signal: timeout() }));
