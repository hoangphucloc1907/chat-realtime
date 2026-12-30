// Accounts and requests for the tools that put load on a running `local` environment: reconcile.mjs and
// tests/Load/slow-clients.mjs. Signs in with development tokens (Auth__DevTokens), which other environments refuse.
import { randomUUID } from 'node:crypto';

export const api = process.env.CHATCORE_API_URL ?? 'http://localhost:18080';
const mailpit = process.env.CHATCORE_MAILPIT_URL ?? 'http://localhost:8025';

/** An account made as a person makes it, with the link of the email. Returns its ID. */
export async function createPerson() {
  const name = `r${randomUUID().replaceAll('-', '').slice(0, 16)}`;
  const email = `${name}@example.test`;
  const password = `${randomUUID()} sentence`;
  await call(null, '/v1/auth/register', { email, locale: 'en' });
  const token = await repeat(async () => {
    const { messages } = await getJson(`${mailpit}/api/v1/search?query=to:${email}`);
    if (messages.length === 0) return undefined;
    const { Text: text } = await getJson(`${mailpit}/api/v1/message/${messages[0].ID}`);
    return /#token=(\S+)/.exec(text)?.[1];
  }, 'the email with the link');
  // The service for breached passwords may be slow at first (503).
  await repeat(async () => {
    const answer = await send(null, '/v1/auth/verify-email', { token, password, display_name: name, username: name });
    return answer.status === 204 || undefined;
  }, 'the account');
  const { user } = await call(null, '/v1/auth/login', { email, password, device: { name: 'load test' } });
  return user.id;
}

async function repeat(attempt, what) {
  for (let count = 0; count < 60; count++) {
    const result = await attempt();
    if (result !== undefined) return result;
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
  throw new Error(`Waited 30 s for ${what}`);
}

export function send(who, route, body) {
  return fetch(api + route, {
    method: body === undefined ? 'GET' : 'POST',
    headers: {
      'Content-Type': 'application/json',
      'Idempotency-Key': randomUUID(),
      ...(who && { Authorization: `Bearer dev.${who.user}.${who.device}` }),
    },
    body: body && JSON.stringify(body),
  });
}

export async function call(who, route, body) {
  const answer = await send(who, route, body);
  if (!answer.ok) throw new Error(`${route.split('?')[0]} answered ${answer.status}`);
  const text = await answer.text();
  return text === '' ? undefined : JSON.parse(text);
}

async function getJson(url) {
  return (await fetch(url)).json();
}
