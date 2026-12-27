// The message reconciliation tool (test-strategy §4, KPI-13, KPI-18, KPI-19): sends messages through a running `local`
// environment, lets several clients show them, and compares with what the server has. Exit code 1 when something was lost,
// duplicated or out of order. Needs Docker, for k6.
//
//   node scripts/reconcile.mjs run [--seconds 30] [--rate 20] [--senders 5] [--receivers 6] [--conversations 5]
//                                  [--settle 15] [--out <folder>] [--fault duplicate|reorder|drop]
//   node scripts/reconcile.mjs check <folder>     compares an earlier run again, for example after a restore (QS-008b)
//
// During `run` you can break things: kill an api or a gateway, restart Valkey. `--fault` breaks the clients instead, to
// see that the tool notices. Addresses: CHATCORE_API_URL (default http://localhost:18080), CHATCORE_MAILPIT_URL
// (http://localhost:8025) and CHATCORE_APP_URL (the origin that the gateways allow; default: the address of the api).
//
// Only for `local`: it signs in with development tokens (Auth__DevTokens), which other environments refuse.
import { spawnSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { chmodSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { parseArgs } from 'node:util';
import { describeResult, isClean, readEvents, reconcile } from './reconciliation.mjs';

// AGPL-3.0, run as a separate program and not modified (table in the oss-research skill).
const image = 'grafana/k6:2.4.0@sha256:d41bb79cd8de5a7ad619b53570e3712633e8bff0937010a5c6c57a4747e7a276';
const root = path.resolve(import.meta.dirname, '..');
const api = process.env.CHATCORE_API_URL ?? 'http://localhost:18080';
const mailpit = process.env.CHATCORE_MAILPIT_URL ?? 'http://localhost:8025';
const origin = process.env.CHATCORE_APP_URL ?? api;

const GROUPS_PER_PERSON = 10;

const { values, positionals } = parseArgs({
  allowPositionals: true,
  options: {
    seconds: { type: 'string', default: '30' },
    rate: { type: 'string', default: '20' },
    senders: { type: 'string', default: '5' },
    receivers: { type: 'string', default: '6' },
    conversations: { type: 'string', default: '5' },
    settle: { type: 'string', default: '15' },
    out: { type: 'string' },
    fault: { type: 'string', default: '' },
  },
});
const [command, folder] = positionals;
if (command === 'run') await run();
else if (command === 'check' && folder) await check(path.resolve(folder));
else {
  console.error('Usage: node scripts/reconcile.mjs run [options] | check <folder>');
  process.exitCode = 2;
}

async function run() {
  if (!['', 'duplicate', 'reorder', 'drop'].includes(values.fault)) throw new Error(`Unknown fault ${values.fault}`);
  const number = (name) => {
    const value = Number(values[name]);
    if (!Number.isInteger(value) || value < 1) throw new Error(`--${name} must be a whole number from 1 on`);
    return value;
  };
  const out = path.resolve(values.out ?? mkdtempSync(path.join(tmpdir(), 'reconcile-')));
  mkdirSync(out, { recursive: true });
  chmodSync(out, 0o777); // k6 runs as another user in its container.
  rmSync(path.join(out, 'events.jsonl'), { force: true }); // k6 would add to it.

  if (number('conversations') > number('senders') * GROUPS_PER_PERSON) {
    throw new Error(`One person may create ${GROUPS_PER_PERSON} groups per hour (BR-025): take more senders`);
  }
  const people = [];
  for (let index = 0; index < number('senders'); index++) people.push(await createPerson());
  const onDevice = (user) => ({ user, device: randomUUID() });
  const senders = people.map(onDevice);
  const conversations = [];
  for (let index = 0; index < number('conversations'); index++) {
    const owner = senders[index % senders.length];
    const { id } = await call(owner, '/v1/conversations/groups', {
      title: 'Reconciliation',
      member_ids: people.filter((each) => each !== owner.user),
    });
    conversations.push(id);
  }
  // Devices of their own, so everybody who sends also has a device that receives.
  const receivers = Array.from({ length: number('receivers') }, (_, index) => onDevice(people[index % people.length]));
  const plan = { senders, receivers, conversations };
  writeFileSync(path.join(out, 'plan.json'), JSON.stringify(plan));

  console.log(`Results: ${out}`);
  const inContainer = (address) =>
    process.platform === 'linux' ? address : address.replace(/\/\/(localhost|127\.0\.0\.1)/, '//host.docker.internal');
  const realtime = `${inContainer(api).replace(/^http/, 'ws')}/rt/v1`;
  const settings = {
    API: inContainer(api),
    REALTIME: realtime,
    ORIGIN: origin,
    SECONDS: number('seconds'),
    RATE: number('rate'),
    SETTLE_SECONDS: number('settle'),
    FAULT: values.fault,
  };
  const { status, error } = spawnSync(
    'docker',
    [
      ...['run', '--rm', ...(process.platform === 'linux' ? ['--network', 'host'] : [])],
      ...['-v', `${path.join(root, 'tests/Load')}:/repo/tests/Load:ro`],
      ...['-v', `${path.join(root, 'web/src/sync/core')}:/repo/web/src/sync/core:ro`],
      ...['-v', `${out}:/out`],
      ...Object.entries(settings).flatMap(([name, value]) => ['-e', `${name}=${value}`]),
      ...[image, 'run', '--no-usage-report', '--quiet', '--log-format', 'raw'],
      ...['--console-output', '/out/events.jsonl', '/repo/tests/Load/chat.js'],
    ],
    { stdio: 'inherit' },
  );
  if (error) throw error;
  if (status !== 0) throw new Error(`k6 ended with ${status}`);
  await check(out);
}

async function check(out) {
  const plan = JSON.parse(readFileSync(path.join(out, 'plan.json'), 'utf8'));
  const events = readEvents(readFileSync(path.join(out, 'events.jsonl'), 'utf8'));
  const history = new Map();
  for (const conversation of plan.conversations)
    history.set(conversation, await readHistory(plan.senders[0], conversation));
  const result = reconcile(events, history);
  writeFileSync(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
  console.log(describeResult(result));
  console.log(isClean(result) ? 'PASS' : 'FAIL');
  if (!isClean(result)) process.exitCode = 1;
}

/** Empty when the conversation does not exist (any more), as after a restore to a time before it. */
async function readHistory(reader, conversation) {
  const messages = [];
  for (;;) {
    const route = `/v1/conversations/${conversation}/messages?after_seq=${messages.at(-1)?.seq ?? 0}&limit=100`;
    const answer = await send(reader, route);
    if (answer.status === 404) return [];
    if (!answer.ok) throw new Error(`The history answered ${answer.status}`);
    const page = await answer.json();
    // The texts of a run are its own numbers. System messages have none.
    messages.push(...page.items.map(({ seq, id, content }) => ({ seq, id, text: content?.[0]?.text })));
    if (!page.has_more_after || page.items.length === 0) return messages;
  }
}

/** An account made as a person makes it, with the link of the email. Returns its ID. */
async function createPerson() {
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
  const { user } = await call(null, '/v1/auth/login', { email, password, device: { name: 'reconcile' } });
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

function send(who, route, body) {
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

async function call(who, route, body) {
  const answer = await send(who, route, body);
  if (!answer.ok) throw new Error(`${route.split('?')[0]} answered ${answer.status}`);
  const text = await answer.text();
  return text === '' ? undefined : JSON.parse(text);
}

async function getJson(url) {
  return (await fetch(url)).json();
}
