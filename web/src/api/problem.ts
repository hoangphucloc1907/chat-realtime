import type { Schema } from './generated/contract';

/** An error the UI translates by `code` (CG-48); the texts of the server are not kept. */
export interface Problem {
  /**
   * The code of the server. For an error in one field it is `<field>.<code>`, as in `email.invalid_format`, the form the
   * codes of business rules have anyway (`password.too_short`). `network`: no answer arrived.
   */
  code: string;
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
    retryAfterSeconds: body.retry_after_seconds,
  };
}

const isObject = (value: unknown) => typeof value === 'object' && value !== null;
