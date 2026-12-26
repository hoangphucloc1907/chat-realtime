import type { Schema } from './generated/contract';

/** An error the UI translates by `code` (CG-48); the texts of the server are not kept. */
export interface Problem {
  /**
   * The code of the server. For an error in one field it is `<field>.<code>`, as in `email.invalid_format`, the form the
   * codes of business rules have anyway (`password.too_short`). `network`: no answer arrived.
   */
  code: string;
  /** The HTTP status; undefined when there was no answer, or one that cannot be read. */
  status?: number | undefined;
  retryAfterSeconds?: number | undefined;
}

interface Answer {
  response: Response;
  error?: unknown;
}

/** The answer, or null when none arrived. Never throws. */
export async function settle<Result extends Answer>(
  request: Promise<Result>,
): Promise<Result | null> {
  try {
    return await request;
  } catch {
    return null;
  }
}

export type Result<Data> = { data: Data; problem: null } | { data: null; problem: Problem };

/** What the server answered, or why there is nothing. Never throws. */
export async function resultOf<Data>(
  request: Promise<Answer & { data?: Data | undefined }>,
): Promise<Result<Data>> {
  const answer = await settle(request);
  const problem = problemIn(answer);
  if (problem !== null) return { data: null, problem };
  return answer?.data === undefined
    ? { data: null, problem: { code: 'unknown' } }
    : { data: answer.data, problem: null };
}

/** Null when the request succeeded. Never throws. */
export const problemOf = async (request: Promise<Answer>) => problemIn(await settle(request));

export function problemIn(answer: Answer | null): Problem | null {
  if (answer === null) return { code: 'network' };
  if (answer.response.ok) return null;

  // A proxy in between may answer with something else than Problem Details.
  const body = isObject(answer.error) ? (answer.error as Partial<Schema<'Problem'>>) : {};
  const [field] = body.errors ?? [];
  return {
    code:
      field?.pointer === undefined
        ? (body.code ?? 'unknown')
        : `${field.pointer.slice(1)}.${field.code ?? 'invalid_format'}`,
    status: answer.response.status,
    retryAfterSeconds: body.retry_after_seconds,
  };
}

const isObject = (value: unknown) => typeof value === 'object' && value !== null;
