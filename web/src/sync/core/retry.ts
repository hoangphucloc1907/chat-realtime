interface Problem {
  code: string;
  status?: number | undefined;
  retryAfterSeconds?: number | undefined;
}

/** No answer, or none that says whether the server has stored the message. The status decides: codes may be new. */
export const isUncertain = ({ status }: Problem) =>
  status === undefined || status >= 500 || status === 408;

/**
 * Traefik answers 404 as plain text while no api runs. Every 404 of the api has a code of its own (api-guidelines §4).
 * The message has not got to the api, so this is not uncertain.
 */
const isWithoutServer = ({ code, status }: Problem) => status === 404 && code === 'unknown';

/** Trying again by itself can help. Everything else is a refusal, and only the user can decide about it (ADR-0008). */
export const isTemporary = (problem: Problem) =>
  isUncertain(problem) ||
  isWithoutServer(problem) ||
  problem.status === 429 ||
  problem.status === 401;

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
