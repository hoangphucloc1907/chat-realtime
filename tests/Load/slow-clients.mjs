// QS-011: 50 clients that do not read their sockets, beside clients that do. Measures the memory of the gateways, the time
// from sending to receiving for the normal clients, and how the slow ones end and catch up. Needs a running `local`
// environment (docker compose) and its variables: CHATCORE_API_URL, CHATCORE_MAILPIT_URL, CHATCORE_APP_URL,
// COMPOSE_PROJECT_NAME.
//
//   node tests/Load/slow-clients.mjs [--slow 50] [--normal 50] [--rate 50] [--size 4000] [--seconds 60] [--pause 40]
//                                    [--all-read] [--direct] [--own-rate 0] [--beside <folder>]
//
// --all-read: the comparison, in which the slow clients read like the others. --direct: past the proxy.
// --own-rate: every slow client is in a group of its own, with this many messages of 12 KB per second, instead of the group
// of the normal clients. A frame for several clients of a gateway is in its memory once; so only this shows what 50
// queues can take.
// --beside: the slow clients are further devices of people of a run of load.mjs, which puts the load on and measures the
// normal clients. load.mjs starts it in this way.
// k6 cannot do this: it always reads, and only the script would be slow. Here a slow client stops reading its socket, so
// TCP makes the server wait. The clients run in a container in the network of the environment, without the port
// forwarding of Docker, which has buffers of its own.
import { spawn, spawnSync } from 'node:child_process';
import { randomBytes, randomUUID } from 'node:crypto';
import net from 'node:net';
import path from 'node:path';
import { readFileSync } from 'node:fs';
import { parseArgs } from 'node:util';
import { isMainThread, parentPort, Worker, workerData } from 'node:worker_threads';

const WARM_UP_SECONDS = 10;
const image = 'node:24-bookworm';
const mebibytes = (bytes) => Math.round((bytes / 1024 / 1024) * 10) / 10;
const wait = (milliseconds) => new Promise((resolve) => setTimeout(resolve, milliseconds));

if (!isMainThread) await runClients(workerData);
else if (process.env.PLAN) await runInContainer(JSON.parse(process.env.PLAN));
else await runOnHost();

async function runOnHost() {
  const { values } = parseArgs({
    options: {
      slow: { type: 'string', default: '50' },
      normal: { type: 'string', default: '50' },
      rate: { type: 'string', default: '50' },
      size: { type: 'string', default: '4000' },
      seconds: { type: 'string', default: '60' },
      pause: { type: 'string', default: '40' },
      'all-read': { type: 'boolean', default: false },
      direct: { type: 'boolean', default: false },
      'own-rate': { type: 'string', default: '0' },
      beside: { type: 'string' },
    },
  });
  const { api, call, createPerson } = await import('../../scripts/local-accounts.mjs');
  const project = process.env.COMPOSE_PROJECT_NAME ?? 'chat-core';
  const gateways = [`${project}-gateway-1-1`, `${project}-gateway-2-1`];
  // More than one, because catching up is limited per person (SyncPerUser).
  const createPeople = () => Promise.all(Array.from({ length: 10 }, createPerson));
  const createGroup = async (user, member_ids) => {
    const owner = { user, device: randomUUID() };
    return { owner, id: (await call(owner, '/v1/conversations/groups', { title: 'Load', member_ids })).id };
  };
  const beside = values.beside && JSON.parse(readFileSync(path.join(values.beside, 'plan.json'), 'utf8'));
  const people = beside ? [] : await createPeople();
  const group = beside ? null : await createGroup(people[0], people.slice(1));
  const devices = (count) =>
    Array.from({ length: Number(count) }, (_, index) => ({
      user: people[index % 10],
      device: randomUUID(),
      conversation: group.id,
    }));
  const ownGroups = [];
  const slow = beside ? await chooseSlow(beside) : devices(values.slow);
  /** People who are not online in that run, or further devices of those who are. */
  async function chooseSlow({ others, receivers }) {
    const count = Number(values.slow);
    const device = (user, conversation) => ({ user, device: randomUUID(), conversation });
    if (Number(values['own-rate']) === 0) {
      const writing = receivers.flat().filter(({ conversations }) => conversations.length > 0);
      const step = writing.length / count;
      return Array.from({ length: count }, (_, index) => writing[Math.floor(index * step)]).map(
        ({ user, conversations }) => device(user, conversations.at(-1).id),
      );
    }
    const chosen = [];
    for (let index = 0; index < count; index++) {
      const own = await createGroup(others[index], [others[count + index]]);
      ownGroups.push(own);
      chosen.push(device(others[count + index], own.id));
    }
    return chosen;
  }
  if (!beside && Number(values['own-rate']) > 0) {
    let others = [];
    for (const [index, client] of slow.entries()) {
      if (others.length === 0) others = await createPeople();
      client.user = others.pop();
      ownGroups.push(await createGroup(people[index % 10], [client.user]));
      client.conversation = ownGroups.at(-1).id;
    }
  }
  const plan = {
    group,
    ownGroups,
    ownRate: Number(values['own-rate']),
    slow,
    normal: beside ? [] : devices(values.normal),
    isBeside: Boolean(beside),
    rate: Number(values.rate),
    size: Number(values.size),
    seconds: Number(values.seconds),
    pause: Number(values.pause),
    isPaused: !values['all-read'],
    api: 'http://traefik:8080',
    realtime: values.direct ? ['gateway-1:8080', 'gateway-2:8080'] : ['traefik:8080'],
    origin: process.env.CHATCORE_APP_URL ?? api,
  };
  const since = new Date().toISOString();
  const container = spawn(
    'docker',
    [
      ...['run', '--rm', '-i', '--network', `${project}_default`, '-e', 'PLAN'],
      ...['-v', `${path.resolve(import.meta.dirname)}:/load:ro`, image, 'node', '/load/slow-clients.mjs'],
    ],
    { stdio: ['ignore', 'pipe', 'inherit'], env: { ...process.env, PLAN: JSON.stringify(plan) } },
  );
  let output = '';
  container.stdout.on('data', (part) => (output += part));
  const ended = new Promise((resolve) => container.on('close', resolve));
  const samples = [];
  let isDone = false;
  void ended.then(() => (isDone = true));
  while (!isDone) {
    if (output.includes('LOAD')) samples.push(gateways.map(readMemory));
    if (output.includes('SETTLE')) break;
    await wait(1_000);
  }
  if ((await ended) !== 0) throw new Error('The clients failed');
  const result = JSON.parse(output.slice(output.indexOf('{')));
  const steady = samples.slice(WARM_UP_SECONDS / 2);
  const memory = Object.fromEntries(
    ['anon', 'sock', 'both'].map((kind) => {
      const sums = steady.map((each) => each.reduce((sum, one) => sum + one[kind], 0)).sort((a, b) => a - b);
      return [kind, { median: mebibytes(sums[sums.length >> 1]), max: mebibytes(sums.at(-1)) }];
    }),
  );
  const closedAsSlow = gateways
    .map((name) => spawnSync('docker', ['logs', '--since', since, name], { encoding: 'utf8' }).stdout)
    .join('')
    .split('\n')
    .filter((line) => line.includes('read too slowly')).length;
  const mode = [plan.isPaused ? 'slow' : 'all read', values.direct ? 'direct' : 'proxy', `own rate ${plan.ownRate}`].join();
  console.log(JSON.stringify({ mode, ...result, closedAsSlow, memoryOfBothGatewaysMiB: memory }));
}

/** What the processes of the container use, and the buffers of its sockets in the kernel. */
function readMemory(container) {
  const { stdout } = spawnSync('docker', ['exec', container, 'cat', '/sys/fs/cgroup/memory.stat'], { encoding: 'utf8' });
  const read = (name) => Number(new RegExp(`^${name} (\\d+)$`, 'm').exec(stdout)?.[1] ?? NaN);
  const [anon, sock] = [read('anon'), read('sock')];
  return { anon, sock, both: anon + sock };
}

/** The slow clients in a thread of their own, so that their work does not show in the times of the others. */
async function runInContainer(plan) {
  const start = (role) => {
    const worker = new Worker(new URL(import.meta.url), { workerData: { ...plan, role } });
    worker.on('error', (error) => {
      console.error(error);
      process.exit(1);
    });
    return { worker, next: () => new Promise((resolve) => worker.once('message', resolve)) };
  };
  const both = [start('normal'), start('slow')];
  await Promise.all(both.map(({ next }) => next())); // Connected.
  console.log('LOAD');
  both.forEach(({ worker }) => worker.postMessage('go'));
  const sent = await both[0].next();
  console.log('SETTLE');
  both[1].worker.postMessage(sent.last);
  const [normal, slow] = await Promise.all(both.map(({ next }) => next()));
  const messages = Object.values(sent.last).reduce((sum, last) => sum + last, 0);
  console.log(JSON.stringify({ messages, normal, slow }));
  process.exit(0);
}

async function runClients(plan) {
  const { role, realtime } = plan;
  const tell = (message) => parentPort.postMessage(message);
  const heard = () => new Promise((resolve) => parentPort.once('message', resolve));
  const delays = [];
  let hasWarmedUp = false;
  const clients = plan[role].map((who, index) => createClient(who, realtime[index % realtime.length]));
  await Promise.all(clients.map((client) => client.connect()));
  await Promise.all(clients.map((client) => client.catchUp())); // The message about the new group.
  tell('ready');
  await heard();
  if (role === 'normal') {
    setTimeout(() => (hasWarmedUp = true), WARM_UP_SECONDS * 1_000);
    const texts = (length, letter) => () => `${Date.now()} ${letter.repeat(length)}`.slice(0, length);
    const all = [
      ...(plan.isBeside ? [] : [send(plan.group, plan.rate, texts(plan.size, 'x'))]),
      ...plan.ownGroups.map((group) => send(group, plan.ownRate, texts(4_000, 'ế'))),
    ];
    const last = Object.fromEntries(await Promise.all(all));
    if (all.length === 0) await wait(plan.seconds * 1_000); // Others send.
    tell({ last });
    await wait(5_000);
    const sorted = delays.sort((a, b) => a - b);
    const at = (share) => sorted.length === 0 ? null : Math.round(sorted[Math.floor(sorted.length * share)] * 10) / 10;
    tell({
      received: delays.length,
      incomplete: clients.filter(({ seen, conversation }) => seen.size !== last[conversation]).length,
      milliseconds: { p50: at(0.5), p95: at(0.95), p99: at(0.99), max: at(0.99999) },
    });
    return;
  }

  const ending = heard();
  let isEnding = false;
  const ends = {};
  await Promise.all(
    clients.map(async (client) => {
      if (plan.isPaused) await beSlow(client);
    }),
  );
  const last = await ending;
  await wait(2_000);
  await Promise.all(clients.map((client) => client.catchUp()));
  tell({
    ends,
    // Of a conversation in which others write, all that is known is that there must be no gap.
    incomplete: clients.filter(({ seen, conversation }) => seen.size !== (last[conversation] ?? Math.max(...seen))).length,
  });

  /** Stops reading, reads again after a while, and comes back when the server has given up. */
  async function beSlow(client) {
    void ending.then(() => (isEnding = true));
    const until = Date.now() + plan.seconds * 1_000;
    while (!isEnding && Date.now() + 2_000 < until) {
      client.socket.pause();
      await wait(Math.min(plan.pause * 1_000 * (0.75 + Math.random() / 2), until - Date.now()));
      client.socket.resume();
      const end = await Promise.race([client.ended, wait(3_000).then(() => 'still open')]);
      ends[end] = (ends[end] ?? 0) + 1;
      if (end === 'still open') continue;
      await wait(Math.random() * 1_000);
      await client.connect();
      await client.catchUp();
    }
  }

  /** Returns the group and its last seq. */
  async function send({ id, owner }, rate, createText) {
    const running = [];
    const start = Date.now();
    let last = 0;
    for (let number = 0; number < rate * plan.seconds; number++) {
      await wait(Math.max(0, start + (number * 1_000) / rate - Date.now()));
      const content = [{ type: 'text', text: createText() }];
      running.push(
        request(owner, id, 'POST', { client_msg_id: randomUUID(), type: 'text', content }).then(
          ({ seq }) => (last = Math.max(last, seq)),
        ),
      );
    }
    await Promise.all(running);
    return [id, last];
  }

  async function request(who, conversation, method, body, query = '') {
    for (;;) {
      const answer = await fetch(`${plan.api}/v1/conversations/${conversation}/messages${query}`, {
        method,
        headers: { Authorization: `Bearer dev.${who.user}.${who.device}`, 'Content-Type': 'application/json' },
        body: body && JSON.stringify(body),
      });
      if (answer.ok) return answer.json();
      await answer.text();
      if (answer.status !== 429) throw new Error(`${method} answered ${answer.status}`);
      await wait(1_000 * Number(answer.headers.get('Retry-After') ?? 1));
    }
  }

  function createClient(who, address) {
    const client = {
      conversation: who.conversation,
      seen: new Set(),
      socket: null,
      ended: null,
      async connect() {
        const [host, port] = address.split(':');
        const socket = net.connect({ host, port: Number(port) });
        client.socket = socket;
        let code = null;
        client.ended = new Promise((resolve) => {
          socket.on('error', () => undefined); // close follows.
          socket.on('close', () => resolve(code === null ? 'cut without a close frame' : String(code)));
        });
        await new Promise((resolve, reject) => {
          void client.ended.then((end) => reject(new Error(`Not connected: ${end}`)));
          socket.write(
            [
              `GET /rt/v1?ticket=dev.${who.user}.${who.device} HTTP/1.1`,
              ...[`Host: ${address}`, 'Connection: Upgrade', 'Upgrade: websocket', `Origin: ${plan.origin}`],
              ...['Sec-WebSocket-Version: 13', 'Sec-WebSocket-Protocol: chatcore.v1'],
              ...[`Sec-WebSocket-Key: ${randomBytes(16).toString('base64')}`, '', ''],
            ].join('\r\n'),
          );
          const say = (type, data) =>
            socket.write(mask(1, JSON.stringify({ v: 1, type, id: randomUUID(), data })));
          let isUpgraded = false;
          let rest = Buffer.alloc(0);
          socket.on('data', (part) => {
            rest = rest.length === 0 ? part : Buffer.concat([rest, part]);
            if (!isUpgraded) {
              const end = rest.indexOf('\r\n\r\n');
              if (end < 0) return;
              if (!rest.toString('latin1', 0, 12).endsWith('101')) {
                reject(new Error(rest.toString('latin1', 0, 60)));
                return;
              }
              isUpgraded = true;
              rest = rest.subarray(end + 4);
              say('hello', { client: { name: 'load', version: '1.0.0' }, capabilities: [] });
            }
            for (let frame = readFrame(rest); frame !== null; frame = readFrame(rest)) {
              rest = rest.subarray(frame.end);
              if (frame.opcode === 8) {
                code = frame.payload.length >= 2 ? frame.payload.readUInt16BE() : 1005;
                socket.end(mask(8, frame.payload));
              } else if (frame.opcode === 1) onText(frame.payload.toString(), resolve);
            }
          });
          const ping = setInterval(() => say('ping', {}), 20_000);
          void client.ended.then(() => clearInterval(ping));
        });
      },
      /** As in realtime-protocol §9, from the last message without a gap before it. */
      async catchUp() {
        let after = 0;
        while (client.seen.has(after + 1)) after++;
        for (;;) {
          const page = await request(who, who.conversation, 'GET', undefined, `?after_seq=${after}&limit=100`);
          for (const { seq } of page.items) client.seen.add(seq);
          if (!page.has_more_after || page.items.length === 0) return;
          after = page.items.at(-1).seq;
        }
      },
    };
    function onText(text, onHello) {
      const { type, data } = JSON.parse(text);
      if (type === 'hello_ok') onHello();
      if (type !== 'message.new' || data.message.conversation_id !== client.conversation) return;
      client.seen.add(data.message.seq);
      if (role === 'normal' && hasWarmedUp) delays.push(Date.now() - Number(data.message.content[0].text.split(' ', 1)[0]));
    }
    return client;
  }
}

/** One frame of the client; those have to be masked (RFC 6455 §5.3). */
function mask(opcode, content) {
  const payload = Buffer.from(content);
  const key = randomBytes(4);
  const head = payload.length < 126 ? [128 | payload.length] : [128 | 126, payload.length >> 8, payload.length & 255];
  return Buffer.concat([Buffer.from([128 | opcode, ...head]), key, payload.map((byte, index) => byte ^ key[index % 4])]);
}

/** The first complete frame of the server, which sends each message in one frame. */
function readFrame(bytes) {
  if (bytes.length < 2) return null;
  const short = bytes[1] & 127;
  const start = short < 126 ? 2 : short === 126 ? 4 : 10;
  if (bytes.length < start) return null;
  const length = short < 126 ? short : short === 126 ? bytes.readUInt16BE(2) : Number(bytes.readBigUInt64BE(2));
  const end = start + length;
  return bytes.length < end ? null : { opcode: bytes[0] & 15, payload: bytes.subarray(start, end), end };
}
