import { api } from './client';
import type { paths } from './generated/contract';
import { problemIn, problemOf, settle, type Problem } from './problem';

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

export interface LinkCheck {
  /** The address of the account; null when the check itself did not work. */
  email: string | null;
  problem: Problem | null;
}

/**
 * Whether the link still works, without using it up (OQ-034). The page waits for this answer, so not for long: without
 * one it shows the form anyway.
 */
export async function checkVerificationLink(token: string): Promise<LinkCheck> {
  const answer = await settle(
    api.POST('/v1/auth/verify-email/check', {
      body: { token },
      signal: AbortSignal.timeout(5_000),
    }),
  );
  return { email: answer?.data?.email ?? null, problem: problemIn(answer) };
}
