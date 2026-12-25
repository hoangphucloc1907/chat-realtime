import { vi } from 'vitest';

export interface SentRequest {
  path: string;
  body: unknown;
}

/** Replaces the network. Every request takes the next answer; the last one repeats. An Error means no connection. */
export function answerWith(...answers: (Response | Error)[]) {
  const sent: SentRequest[] = [];
  vi.stubGlobal('fetch', async (request: Request) => {
    sent.push({ path: new URL(request.url).pathname, body: await request.json() });
    const answer = answers.length > 1 ? answers.shift() : answers[0];
    if (answer === undefined || answer instanceof Error) {
      throw answer ?? new Error('No answer prepared');
    }
    return answer.clone();
  });
  return sent;
}

export const accepted = () => new Response(null, { status: 202 });
export const noContent = () => new Response(null, { status: 204 });

export const problem = (status: number, body: object) =>
  new Response(JSON.stringify({ type: '/problems/x', title: 'Raw title', status, ...body }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });

export const fieldProblem = (pointer: string, code: string) =>
  problem(400, { code: 'validation_error', errors: [{ pointer, code, detail: 'Raw detail' }] });
