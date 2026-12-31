import { authorized } from './authorized';
import { api } from './client';
import { deviceName, rememberDevice, rememberedDevice } from './device';
import type { paths, Schema } from './generated/contract';
import { problemIn, problemOf, resultOf, settle, type Problem, type Result } from './problem';

type Body<Path extends '/v1/auth/register' | '/v1/auth/verify-email' | '/v1/auth/password/change'> =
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

/** Asks for a link to a new password, also again (FR-005). The answer never says whether the address has an account. */
export async function requestPasswordLink(email: string): Promise<Problem | null> {
  const problem = await problemOf(
    api.POST('/v1/auth/password/forgot', { body: { email }, signal: timeout() }),
  );
  // The flag is off. The general text for 404 is the one of the registration.
  return problem?.status === 404 ? { ...problem, code: 'password_reset.closed' } : problem;
}

/** Whether the link still works, without using it up (OQ-037). As for the other link, not for long. */
export const checkPasswordLink = (token: string) =>
  problemOf(
    api.POST('/v1/auth/password/reset/check', {
      body: { token },
      signal: AbortSignal.timeout(5_000),
    }),
  );

/**
 * Sets a new password with the token of the link and ends every session of the account. This browser counts as known to
 * the account from then on, so the sign-in that follows works also while strangers use up its attempts (F15).
 */
export async function resetPassword(token: string, password: string): Promise<Problem | null> {
  const id = rememberedDevice();
  const answer = await settle(
    api.POST('/v1/auth/password/reset', {
      body: {
        token,
        new_password: password,
        device: { name: deviceName(), ...(id !== undefined && { id }) },
      },
      signal: timeout(),
    }),
  );
  const problem = problemIn(answer);
  if (problem === null && answer?.data !== undefined) rememberDevice(answer.data.device_id);
  return problem;
}

/** Changes the password of the user who is signed in (FR-009). The session of this browser goes on. */
export async function changePassword(
  body: Required<Body<'/v1/auth/password/change'>>,
): Promise<Problem | null> {
  const problem = await problemOf(
    authorized.POST('/v1/auth/password/change', { body, signal: timeout() }),
  );
  if (problem?.status === 404) return { ...problem, code: 'password_change.closed' };
  // Here it is about one field, not about email and password as when signing in.
  return problem?.code === 'auth.invalid_credentials'
    ? { ...problem, code: 'current_password.wrong' }
    : problem;
}

type Hidden = Result<boolean>;
const hiddenIn = ({ data, problem }: Result<Schema<'Me'>>): Hidden => {
  if (data !== null && typeof data.presence_hidden === 'boolean') {
    return { data: data.presence_hidden, problem: null };
  }
  return { data: null, problem: problem ?? { code: 'unknown' } };
};

/** Whether the user hides their status, asked at the server: another device may have changed it. */
export const isStatusHidden = async () =>
  hiddenIn(await resultOf(authorized.GET('/v1/me', { signal: timeout() })));

/**
 * Hides from others whether this user is online, and from this user whether the others are (FR-063). Returns what is stored
 * now.
 */
export async function hideStatus(isHidden: boolean): Promise<Hidden> {
  const { data, problem } = hiddenIn(
    await resultOf(
      authorized.PATCH('/v1/me', { body: { presence_hidden: isHidden }, signal: timeout() }),
    ),
  );
  if (problem === null) return { data, problem };
  return {
    data: null,
    problem: problem.status === 404 ? { ...problem, code: 'profile.closed' } : problem,
  };
}
