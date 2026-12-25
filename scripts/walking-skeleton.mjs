// Demo of STORY-0009 on the running local profile: a message from A travels through the API, PostgreSQL and Valkey
// Streams to B on another gateway. Uses the development sign-in, so it works only with the local profile.
// Usage: node scripts/walking-skeleton.mjs
import { execFileSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';

const http = 'http://localhost:' + (process.env.CHATCORE_HTTP_PORT ?? '18080');
const workspace = '00000000-0000-7000-8000-000000000001';

// UUIDv7: 48 bits of time, then random bits.
function uuid() {
  const bytes = randomBytes(16);
  bytes.writeUIntBE(Date.now(), 0, 6);
  bytes[6] = (bytes[6] & 0x0f) | 0x70;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  return bytes.toString('hex').replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5');
}

const inContainer = (service, command, input) =>
  execFileSync(
    'docker',
    ['compose', '--profile', 'local', 'exec', '-T', service, 'sh', '-c', command],
    { input, encoding: 'utf8', stdio: ['pipe', 'pipe', 'inherit'] },
  ).trim();

const user = () => {
  const id = uuid();
  const device = uuid();
  return { id, device, token: ['dev', id, device].join('.') };
};

// The gateway that holds the connection of a user, as the API sees it.
function gatewayOf({ id, device }) {
  const auth = 'VALKEYCLI_AUTH="$(cat /run/secrets/redis_password)"';
  return inContainer('valkey', `${auth} valkey-cli hget rt:route:${id} ${device}`).split('|')[0];
}

async function connect(person) {
  const response = await fetch(http + '/v1/realtime/tickets', {
    method: 'POST',
    headers: { authorization: 'Bearer ' + person.token },
  });
  if (response.status !== 201) throw new Error('No ticket: HTTP ' + response.status);
  const { ticket, url } = await response.json();
  return new Promise((resolve, reject) => {
    // A browser sends Origin by itself.
    const socket = new WebSocket(url + '?ticket=' + ticket, {
      protocols: 'chatcore.v1',
      headers: { origin: process.env.CHATCORE_APP_URL ?? http },
    });
    const messages = [];
    socket.onerror = () => reject(new Error('The WebSocket could not be opened'));
    socket.onopen = () => {
      const client = { name: 'walking-skeleton', version: '1.0.0' };
      const data = { client, capabilities: [] };
      socket.send(JSON.stringify({ v: 1, type: 'hello', id: uuid(), data }));
    };
    socket.onmessage = ({ data }) => {
      const frame = JSON.parse(data);
      if (frame.type === 'hello_ok') resolve({ socket, messages });
      if (frame.type === 'message.new') messages.push({ frame, at: performance.now() });
    };
  });
}

async function send(person, conversation, text, clientMsgId) {
  const at = performance.now();
  const response = await fetch(http + '/v1/conversations/' + conversation + '/messages', {
    method: 'POST',
    headers: { authorization: 'Bearer ' + person.token, 'content-type': 'application/json' },
    body: JSON.stringify({
      client_msg_id: clientMsgId,
      type: 'text',
      content: [{ type: 'text', text }],
    }),
  });
  return { status: response.status, message: await response.json(), at };
}

const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
let failed = false;
function report(name, passed, detail) {
  if (!passed) failed = true;
  console.log((passed ? 'PASS  ' : 'FAIL  ') + name + ' (' + detail + ')');
}

const alice = user();
const a = await connect(alice);
// Traefik chooses the gateway; new people connect until one is on the other gateway.
let bob;
let b;
for (let attempt = 0; attempt < 20; attempt++) {
  bob = user();
  b = await connect(bob);
  if (gatewayOf(bob) !== gatewayOf(alice)) break;
  b.socket.close();
}
report(
  'A and B are on different gateways',
  gatewayOf(alice) !== gatewayOf(bob),
  gatewayOf(alice) + ' and ' + gatewayOf(bob),
);

const conversation = uuid();
inContainer(
  'postgres',
  'psql -q -v ON_ERROR_STOP=1 -U postgres chatcore',
  `INSERT INTO messaging.conversations (id, workspace_id, kind, created_by, member_count)
     VALUES ('${conversation}', '${workspace}', 'group', '${alice.id}', 2);
   INSERT INTO messaging.conversation_members (conversation_id, user_id, workspace_id, joined_at_seq)
     VALUES ('${conversation}', '${alice.id}', '${workspace}', 0), ('${conversation}', '${bob.id}', '${workspace}', 0);`,
);

const id = uuid();
const first = await send(alice, conversation, 'Xin chào từ A 👋', id);
report(
  'The API stored the message',
  first.status === 201 && first.message.seq === 1,
  'HTTP ' + first.status + ', seq ' + first.message.seq,
);
for (let wait = 0; wait < 100 && b.messages.length === 0; wait++) await pause(20);
const received = b.messages[0]?.frame.data.message;
report(
  'B received the same message',
  received?.id === first.message.id,
  'text: ' + received?.content[0].text,
);
if (received)
  console.log('      ' + (b.messages[0].at - first.at).toFixed(0) + ' ms from the request to B');

const second = await send(alice, conversation, 'Xin chào từ A 👋', id);
const same = second.message.id === first.message.id && second.message.seq === first.message.seq;
report(
  'Resending the same client_msg_id returns the first message',
  second.status === 200 && same,
  'HTTP ' + second.status,
);
await pause(500);
report('B did not receive it twice', b.messages.length === 1, b.messages.length + ' frame');
const rows = inContainer(
  'postgres',
  `psql -At -U postgres chatcore -c "SELECT count(*) FROM messaging.messages WHERE conversation_id = '${conversation}'"`,
);
report('PostgreSQL holds one row', rows === '1', rows);

if (process.argv.includes('--json')) {
  console.log(JSON.stringify({ response: first.message, frame: b.messages[0]?.frame }));
}
a.socket.close();
b.socket.close();
process.exitCode = failed ? 1 : 0;
