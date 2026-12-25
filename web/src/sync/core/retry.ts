interface Problem {
  code: string;
  retryAfterSeconds?: number | undefined;
}

/** No answer, or none that says whether the server has stored the message. */
export const isUncertain = ({ code }: Problem) =>
  ['network', 'unknown', 'unavailable', 'internal_error'].includes(code);

/** Trying again by itself can help. Everything else is a refusal, and only the user can decide about it (ADR-0008). */
export const isTemporary = (problem: Problem) =>
  isUncertain(problem) || problem.code === 'rate_limited' || problem.code === 'unauthorized';

/** ASSUMPTION, as for reconnecting (realtime-protocol §9): 1 s, 2 s, 4 s … at most 30 s. */
const FIRST = 1_000;
const LONGEST = 30_000;

/**
 * How long to wait before the next attempt: backoff with full jitter, so that many clients do not come back at once, but
 * never less than the server asks for.
 *
 * @param attempts How many have failed.
 * @param random From 0 to 1.
 */
export function pauseBefore(attempts: number, problem: Problem, random: number): number {
  const longest = Math.min(FIRST * 2 ** (attempts - 1), LONGEST);
  return Math.max(longest * random, (problem.retryAfterSeconds ?? 0) * 1_000);
}
