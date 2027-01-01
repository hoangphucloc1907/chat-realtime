// The load tests of QS-001, QS-002, QS-010 and QS-019 (performance-and-chaos-plan §2). Needs Docker, and a `local`
// environment that nobody else uses:
//
//   node tests/Load/load.mjs start                 builds and starts it: two api, two gateways, worker, metrics
//   node tests/Load/load.mjs run [--hot] [--seconds 120] [--rate 100] [--connections 1000] [--no-activity] [--slow same|own]
//                                 [--all-read] [--out <folder>]
//
// `run` makes people and conversations by the model of quality-attributes §1 when there are none yet, puts the load on,
// reconciles what every device has shown with what the server has, and compares the times of the clients with those of the
// servers. Exit code 1 when a message was lost, doubled or out of order, or when the generator was too slow to be
// believed; a goal that is missed is a result and no error. --hot: a group of 500 people with 20 messages per second as
// well. --slow: 50 further devices that hardly read (QS-011), in the same conversations or each in a group of its own with
// 5 messages of 12 KB per second; with --all-read they read, for the comparison. Results: summary.json, samples.json and report.json in the folder.
//
// Variables as for docker compose: COMPOSE_PROJECT_NAME, CHATCORE_*_PORT, CHATCORE_API_URL, CHATCORE_APP_URL.
import { spawn, spawnSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { chmodSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { parseArgs } from 'node:util';
import { api, call } from '../../scripts/local-accounts.mjs';
import { describeResult, isClean, readEvents, reconcile } from '../../scripts/reconciliation.mjs';

const image = 'grafana/k6:2.4.0@sha256:d41bb79cd8de5a7ad619b53570e3712633e8bff0937010a5c6c57a4747e7a276';
const root = path.resolve(import.meta.dirname, '../..');
const project = process.env.COMPOSE_PROJECT_NAME ?? 'chat-core';
const SERVICES = ['api', 'api-2', 'gateway-1', 'gateway-2', 'worker', 'postgres', 'valkey', 'traefik', 'lgtm'];
const container = (service) => `${project}-${service}-1`;

/** quality-attributes §1: 30% of the people are online, each with 1.3 devices (W-DEV). */
const ONLINE_SHARE = 0.3;
const DEVICES_PER_PERSON = 1.3;
const LARGE_GROUPS = [25, 30, 40, 50, 60, 80, 100, 150, 250];
const SMALL_GROUPS = 150;
const HOT_GROUP = { people: 500, rate: 20 };
/** QS-019. */
const PAIRS = 100;
const DEVICES_PER_VU = 25;
const WARM_UP = 30;

function docker(args, options = {}) {
  const { status, stdout, error } = spawnSync('docker', args, { encoding: 'utf8', maxBuffer: 2 ** 30, ...options });
  if (error) throw error;
  if (status !== 0) throw new Error(`docker ${args.slice(0, 3).join(' ')} ended with ${status}`);
  return stdout;
}

function start() {
  const files = ['-f', 'compose.yaml', '-f', 'tests/Load/compose.load.yaml'];
  const services = [...SERVICES, 'mailpit'];
  docker(['compose', ...files, '--profile', 'local', 'up', '--build', '--wait', ...services], { cwd: root, stdio: 'inherit' });
}

/** As the owner of the tables. The values are numbers and IDs made here. */
const sql = (query) =>
  docker(['exec', '-i', container('postgres'), 'psql', '-U', 'postgres', '-d', 'chatcore', '-qtAX', '-F', ' '], {
    input: query,
    stdio: ['pipe', 'pipe', 'inherit'],
  })
    .split('\n')
    .filter(Boolean);

async function run(args) {
  const { values } = parseArgs({
    args,
    options: {
      hot: { type: 'boolean', default: false },
      seconds: { type: 'string', default: '120' },
      rate: { type: 'string', default: '100' },
      connections: { type: 'string', default: '1000' },
      'no-activity': { type: 'boolean', default: false },
      slow: { type: 'string' },
      'all-read': { type: 'boolean', default: false },
      out: { type: 'string' },
    },
  });
  const [seconds, rate, connections] = ['seconds', 'rate', 'connections'].map((name) => {
    const value = Number(values[name]);
    if (!Number.isInteger(value) || value < 1) throw new Error(`--${name} must be a whole number from 1 on`);
    return value;
  });
  if (values.slow !== undefined && !['same', 'own'].includes(values.slow)) throw new Error('--slow is same or own');
  const out = path.resolve(values.out ?? mkdtempSync(path.join(tmpdir(), 'load-')));
  mkdirSync(out, { recursive: true });
  chmodSync(out, 0o777); // k6 runs as another user in its container.
  for (const name of ['events.jsonl', 'summary.json']) rmSync(path.join(out, name), { force: true });
  console.log(`Results: ${out}`);

  // Their memory is compared with that of another run, and .NET keeps what it once had.
  if (values.slow) docker(['restart', container('gateway-1'), container('gateway-2')], { stdio: 'ignore' });
  const ramp = Math.ceil(connections / 50);
  const plan = await makePlan(connections, values.hot);
  writeFileSync(path.join(out, 'plan.json'), JSON.stringify(plan));

  const settings = {
    API: 'http://traefik:8080',
    REALTIME: 'ws://traefik:8080/rt/v1',
    ORIGIN: process.env.CHATCORE_APP_URL ?? api,
    SECONDS: seconds,
    WARM_UP,
    RAMP: ramp,
    RATE: rate,
    ACTIVITY: values['no-activity'] ? 'off' : 'on',
  };
  const without = await sample(SERVICES.map(container), 6_000);
  const generator = `${project}-k6`;
  const k6 = spawn(
    'docker',
    [
      ...['run', '--rm', '--name', generator, '--network', `${project}_default`, '--user', '0'],
      ...['-v', `${path.join(root, 'tests/Load')}:/repo/tests/Load:ro`],
      ...['-v', `${path.join(root, 'web/src/sync/core')}:/repo/web/src/sync/core:ro`],
      ...['-v', `${out}:/out`],
      ...Object.entries(settings).flatMap(([name, value]) => ['-e', `${name}=${value}`]),
      // Thousands of lines per second: the folder of another operating system takes about 1,200, and the devices would
      // wait for it. So they stay in the container until the end.
      ...['--entrypoint', 'sh', image, '-c'],
      'k6 run --no-usage-report --quiet --log-format raw --console-output /tmp/events.jsonl /repo/tests/Load/load.js;' +
        ' status=$?; cp /tmp/events.jsonl /out/ && exit $status',
    ],
    { stdio: 'inherit' },
  );
  const ended = new Promise((resolve, reject) => {
    k6.on('error', reject);
    k6.on('close', resolve);
  });
  // Only what is between: everybody is connected, the load has run for a while, and has not ended yet.
  const from = (ramp + 5 + WARM_UP) * 1_000;
  const begin = Date.now();
  const inTime = (when, work) =>
    new Promise((resolve) => setTimeout(resolve, Math.max(0, begin + when - Date.now()))).then(work);
  const [before, after, samples, slowClients] = await Promise.all([
    inTime(from, readServers),
    inTime(from + seconds * 1_000, readServers),
    inTime(from, () => sample([...SERVICES.map(container), generator], seconds * 1_000)),
    values.slow && inTime(from - 8_000, () => runSlowClients(out, values, seconds)),
  ]).catch((error) => {
    // It would go on by itself.
    spawnSync('docker', ['rm', '--force', generator]);
    throw error;
  });
  const status = await ended;
  if (!existsSync(path.join(out, 'summary.json'))) throw new Error(`k6 ended with ${status}`);

  const report = {
    settings: {
      ...{ seconds, rate, connections, hot: values.hot, activity: settings.ACTIVITY },
      ...(values.slow && { slow: values.slow, allRead: values['all-read'] }),
    },
    ...summarize(JSON.parse(readFileSync(path.join(out, 'summary.json'), 'utf8')), seconds),
    servers: compareServers(before, after, seconds),
    use: useOf(samples, generator),
    useWithoutLoad: useOf(without, generator),
    ...(slowClients && { slowClients }),
  };
  const result = check(plan, readEvents(readFileSync(path.join(out, 'events.jsonl'), 'utf8')));
  writeFileSync(path.join(out, 'samples.json'), JSON.stringify(samples));
  writeFileSync(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
  report.reconciliation = Object.fromEntries(
    Object.entries(result.problems).map(([kind, list]) => [kind, list.length]),
  );
  // The times would be those of the generator.
  const wanted = rate + (values.hot ? HOT_GROUP.rate : 0);
  const faults = [
    ...(isClean(result) ? [] : ['the reconciliation has found something']),
    ...(report.generator.droppedIterations > 0 ? ['the generator has left out messages'] : []),
    ...(report.messages.sentPerSecond < wanted * 0.99 ? ['it was not sent at the wanted rate'] : []),
    ...(slowClients?.slow.incomplete > 0 ? ['slow devices have lost messages'] : []),
    ...(report.generator.timerDelayMs.p99 > 50 ? ['the timers of the generator were late'] : []),
  ];
  report.faults = faults;
  writeFileSync(path.join(out, 'report.json'), JSON.stringify(report, null, 2));
  console.log(JSON.stringify(report, null, 2));
  console.log(describeResult(result));
  console.log(faults.length === 0 ? 'The run counts.' : `The run does not count: ${faults.join('; ')}.`);
  if (faults.length > 0) process.exitCode = 1;
}

/** Who exists, who is online, and who writes where. People and conversations are made once and used by later runs. */
async function makePlan(connections, isHot) {
  const online = Math.round(connections / DEVICES_PER_PERSON);
  const wanted = Math.round(online / ONLINE_SHARE);
  const findPeople = () => sql("SELECT id FROM identity.users WHERE username LIKE 'load\\_%' ORDER BY username");
  const existing = findPeople().length;
  const missing = wanted - existing;
  const largest = isHot ? HOT_GROUP.people : Math.max(...LARGE_GROUPS);
  if (wanted < largest) throw new Error(`Too few people for a group of ${largest}: take more connections`);
  // The conversations were made for those who were there then, and others would have none.
  if (existing > 0 && missing > 0)
    throw new Error(`This environment has the people for fewer connections: start it again without its volumes`);
  // Straight into the table: with the api each of them costs a mail, a slow hash and a question to a service on the
  // internet, and nobody signs in with a password here.
  if (missing > 0)
    sql(`INSERT INTO identity.users (id, workspace_id, status, username, display_name)
         SELECT uuidv7(), (SELECT id FROM identity.workspaces LIMIT 1), 'active',
                'load_' || lpad((${wanted - missing} + n)::text, 6, '0'), 'Load ' || n
           FROM generate_series(1, ${missing}) n`);
  const people = findPeople().slice(0, wanted);
  const isOnline = new Set(people.slice(0, online));
  await makeConversations(people, [...isOnline], isHot);

  // Direct from the tables, also how far each conversation is: what was there before is not part of this run.
  const conversations = new Map();
  for (const line of sql(`
    SELECT c.id, c.kind, coalesce(c.title, '-'), c.last_seq, string_agg(m.user_id::text, ',')
      FROM messaging.conversations c JOIN messaging.conversation_members m ON m.conversation_id = c.id
     WHERE c.title LIKE 'load-%' OR (c.kind = 'direct' AND c.created_by IN (SELECT id FROM identity.users WHERE username LIKE 'load\\_%'))
     GROUP BY c.id`)) {
    const [id, kind, title, after, members] = line.split(' ');
    const type = kind === 'direct' ? 'direct' : title.slice('load-'.length);
    conversations.set(id, { id, type, after: Number(after), members: members.split(',') });
  }

  const devices = [];
  const ofPerson = new Map([...isOnline].map((user) => [user, { conversations: [], peers: [], devices: [] }]));
  for (const { id, after, type, members } of conversations.values()) {
    if (type === 'hot' && !isHot) continue;
    for (const user of members) {
      const person = ofPerson.get(user);
      if (person === undefined) continue;
      person.conversations.push({ id, after });
      if (type === 'direct') person.peers.push(...members.filter((other) => other !== user).slice(0, 1));
    }
  }
  const addDevice = (user) => {
    const person = ofPerson.get(user);
    const device = {
      user,
      device: randomUUID(),
      conversations: person.conversations,
      peers: person.peers.slice(0, 20),
      reads: person.devices.length === 0,
    };
    person.devices.push(device.device);
    devices.push(device);
  };
  // The second devices first: a pair has to be in one VU, which knows both ends of a read marker (QS-019).
  const users = [...isOnline].slice(0, connections);
  const withTwo = users.slice(0, Math.max(0, connections - users.length));
  for (const user of withTwo) [1, 2].forEach(() => addDevice(user));
  for (const user of users.slice(withTwo.length)) addDevice(user);
  const receivers = [];
  for (let index = 0; index < devices.length; ) {
    let end = Math.min(index + DEVICES_PER_VU, devices.length);
    if (devices[end]?.user === devices[end - 1].user) end++;
    receivers.push(devices.slice(index, end));
    index = end;
  }

  // With a device of its own: the one that sends gets no frame, and here nobody could tell it the answer of the api.
  const sendersOf = ({ members }) =>
    members.filter((user) => ofPerson.has(user)).map((user) => ({ user, device: randomUUID() }));
  const places = (type) =>
    [...conversations.values()]
      .filter((each) => each.type === type)
      .map((each) => ({ id: each.id, online: sendersOf(each) }))
      .filter((each) => each.online.length > 0);
  const [hot] = isHot ? places('hot') : [];
  const plan = {
    others: people.slice(online),
    receivers,
    pairs: withTwo.slice(0, PAIRS),
    conversations: { direct: places('direct'), small: places('small'), large: places('large') },
    ...(hot && { hot: { ...hot, rate: HOT_GROUP.rate } }),
  };
  const count = Object.entries(plan.conversations).map(([type, list]) => `${list.length} ${type}`);
  console.log(
    `${people.length} people, ${users.length} online with ${devices.length} devices; ${count.join(', ')} conversations` +
      (hot ? `, and the group of ${HOT_GROUP.people} with ${hot.online.length} people online` : ''),
  );
  return plan;
}

async function makeConversations(people, online, isHot) {
  const pick = (list) => list[Math.floor(Math.random() * list.length)];
  const some = (count, owner) => {
    const chosen = new Set([owner]);
    while (chosen.size < count) chosen.add(pick(people));
    return [...chosen].slice(1);
  };
  const [groups, hot, directs] = [
    "title IN ('load-small', 'load-large')",
    "title = 'load-hot'",
    "kind = 'direct'",
  ].map((condition) => Number(sql(`SELECT count(*) FROM messaging.conversations WHERE ${condition}`)[0]));
  const work = [];
  const group = (title, size, owner) => () =>
    call({ user: owner, device: randomUUID() }, '/v1/conversations/groups', { title, member_ids: some(size, owner) });
  if (groups === 0) {
    // Each with somebody online, who can write there.
    for (let index = 0; index < SMALL_GROUPS; index++)
      work.push(group('load-small', 3 + Math.floor(Math.random() * 18), online[index % online.length]));
    for (const [index, size] of LARGE_GROUPS.entries()) work.push(group('load-large', size, online.at(-1 - index)));
    for (const user of online)
      for (const peer of some(3, user))
        work.push(() => call({ user, device: randomUUID() }, '/v1/conversations/direct', { user_id: peer }));
  }
  else if (groups < SMALL_GROUPS + LARGE_GROUPS.length || directs < online.length * 1.9) // Some pairs are chosen twice.
    throw new Error('An earlier run has not made all conversations: start the environment again without its volumes');
  if (isHot && hot === 0) work.push(group('load-hot', HOT_GROUP.people, online[Math.floor(online.length / 2)]));
  const next = async () => {
    for (let task = work.pop(); task !== undefined; task = work.pop()) await task();
  };
  await Promise.all(Array.from({ length: 16 }, next));
}

function runSlowClients(out, { slow, 'all-read': isAllRead }, seconds) {
  const tool = spawn(
    process.execPath,
    [
      ...[path.join(import.meta.dirname, 'slow-clients.mjs'), '--beside', out, '--slow', '50', '--seconds', String(seconds)],
      ...(slow === 'own' ? ['--own-rate', '5'] : []),
      ...(isAllRead ? ['--all-read'] : []),
    ],
    { stdio: ['ignore', 'pipe', 'inherit'] },
  );
  let text = '';
  tool.stdout.on('data', (part) => (text += part));
  return new Promise((resolve, reject) => {
    tool.on('error', reject);
    tool.on('close', (status) =>
      status === 0 ? resolve(JSON.parse(text)) : reject(new Error(`The slow clients ended with ${status}`)),
    );
  });
}

/** What the servers count, as it is now: the sums over all of their processes. */
function readServers() {
  const query = (expression) => {
    const url = `http://localhost:9090/api/v1/query?query=${encodeURIComponent(expression)}`;
    return JSON.parse(docker(['exec', container('lgtm'), 'curl', '-sf', url])).data.result;
  };
  // Process by process, because one that was started again begins at 0 and leaves its old numbers for some minutes.
  const buckets = (name, filter = '') => {
    const processes = {};
    for (const { metric, value } of query(`sum by (le, instance) (${name}_bucket{${filter}})`))
      (processes[metric.instance] ??= {})[metric.le] = Number(value[1]);
    return processes;
  };
  const commands = docker(['exec', container('valkey'), 'sh', '-c', 'VALKEYCLI_AUTH="$(cat /run/secrets/redis_password)" valkey-cli info commandstats']);
  const [transactions] = sql("SELECT xact_commit, tup_inserted + tup_updated, blks_read, wal_bytes::bigint FROM pg_stat_database, pg_stat_wal WHERE datname = 'chatcore'");
  return {
    delivery: buckets('chat_delivery_latency_seconds'),
    send: buckets('http_server_request_duration_seconds', 'http_route=~".*conversations/.*/messages",http_request_method="POST"'),
    lock: buckets('chat_seq_lock_wait_seconds'),
    slow: Object.fromEntries(
      query('sum by (instance) (chat_ws_slow_consumer_total)').map(({ metric, value }) => [metric.instance, Number(value[1])]),
    ),
    connections: Number(query('sum(chat_ws_connections)')[0]?.value[1] ?? NaN),
    lagMax: Object.fromEntries(
      query('max by (group) (chat_consumer_lag)').map(({ metric, value }) => [metric.group, Number(value[1])]),
    ),
    valkey: Object.fromEntries(
      [...commands.matchAll(/^cmdstat_([^:]+):calls=(\d+),usec=(\d+)/gm)].map(([, name, calls, usec]) => [
        name,
        { calls: Number(calls), usec: Number(usec) },
      ]),
    ),
    postgres: transactions.split(' ').map(Number),
  };
}

/** Percentiles between two readings, from the buckets of a histogram: as exact as its buckets. */
function percentiles(before, after) {
  const counts = {};
  for (const [name, process] of Object.entries(after))
    for (const [le, count] of Object.entries(process))
      counts[le] = (counts[le] ?? 0) + count - (before[name]?.[le] ?? 0);
  const limits = Object.entries(counts)
    .map(([le, count]) => ({ le: le === '+Inf' ? Infinity : Number(le), count }))
    .sort((a, b) => a.le - b.le);
  const total = limits.at(-1)?.count ?? 0;
  if (total === 0) return null;
  const at = (share) => {
    const index = limits.findIndex(({ count }) => count >= total * share);
    const [low, high] = [limits[index - 1] ?? { le: 0, count: 0 }, limits[index]];
    if (high.le === Infinity) return `> ${low.le * 1_000}`;
    const part = (total * share - low.count) / (high.count - low.count || 1);
    return Math.round((low.le + (high.le - low.le) * part) * 10_000) / 10;
  };
  return { count: total, p50: at(0.5), p95: at(0.95), p99: at(0.99) };
}

function compareServers(before, after, seconds) {
  const perSecond = (value) => Math.round((value / seconds) * 10) / 10;
  const calls = Object.entries(after.valkey)
    .map(([name, { calls, usec }]) => ({
      name,
      calls: perSecond(calls - (before.valkey[name]?.calls ?? 0)),
      busy: perSecond((usec - (before.valkey[name]?.usec ?? 0)) / 10_000),
    }))
    .sort((a, b) => b.calls - a.calls);
  const [commits, rows, blocks, wal] = after.postgres.map((value, index) => value - before.postgres[index]);
  return {
    connections: after.connections,
    deliveryMs: percentiles(before.delivery, after.delivery),
    sendMs: percentiles(before.send, after.send),
    lockWaitMs: percentiles(before.lock, after.lock),
    slowConsumers: Object.entries(after.slow).reduce((sum, [name, count]) => sum + count - (before.slow[name] ?? 0), 0),
    consumerLagAtTheEnd: after.lagMax,
    valkey: {
      commandsPerSecond: perSecond(calls.reduce((sum, { calls: count }) => sum + count, 0) * seconds),
      // Of one core, in percent: time in the commands themselves.
      busyPercent: Math.round(calls.reduce((sum, { busy }) => sum + busy, 0) * 10) / 10,
      most: Object.fromEntries(calls.slice(0, 12).map(({ name, calls: count }) => [name, count])),
    },
    postgres: {
      transactionsPerSecond: perSecond(commits),
      rowsWrittenPerSecond: perSecond(rows),
      blocksReadPerSecond: perSecond(blocks),
      walKiBPerSecond: perSecond(wal / 1_024),
    },
  };
}

/** Processor and memory of every container, every 2 s or so, as `docker stats` says it. */
async function sample(names, milliseconds) {
  const samples = [];
  const stats = spawn('docker', ['stats', '--format', '{{.Name}} {{.CPUPerc}} {{.MemUsage}}', ...names], {
    stdio: ['ignore', 'pipe', 'ignore'],
  });
  let text = '';
  stats.stdout.on('data', (part) => (text += part));
  await new Promise((resolve) => setTimeout(resolve, milliseconds));
  stats.kill();
  const units = { B: 1 / 2 ** 20, KiB: 1 / 1_024, MiB: 1, GiB: 1_024 };
  // Between them are codes that move the cursor of a terminal.
  const line = new RegExp(`(${names.join('|')}) ([\\d.]+)% ([\\d.]+)(B|KiB|MiB|GiB) /`, 'g');
  for (const [, name, cpu, memory, unit] of text.matchAll(line))
    samples.push({ name, cores: Number(cpu) / 100, mebibytes: Number(memory) * units[unit] });
  return samples;
}

function useOf(samples, generator) {
  const use = {};
  for (const name of new Set(samples.map((each) => each.name))) {
    const mine = samples.filter((each) => each.name === name).slice(1); // The first one is about the time before.
    const sorted = (key) => mine.map((each) => each[key]).sort((a, b) => a - b);
    const mean = mine.reduce((sum, { cores }) => sum + cores, 0) / mine.length;
    use[name === generator ? 'generator' : name.slice(project.length + 1, -2)] = {
      cores: Math.round(mean * 100) / 100,
      coresMax: Math.round(sorted('cores').at(-1) * 100) / 100,
      MiB: Math.round(sorted('mebibytes').at(mine.length >> 1)),
      MiBMax: Math.round(sorted('mebibytes').at(-1)),
    };
  }
  return use;
}

function summarize({ metrics }, seconds) {
  const trend = (name) => {
    const values = metrics[name]?.values;
    if (values === undefined || !values.count) return null;
    const round = (value) => Math.round(value * 10) / 10;
    return { count: values.count, p50: round(values.med), p95: round(values['p(95)']), p99: round(values['p(99)']), max: round(values.max) };
  };
  const count = (name) => metrics[name]?.values.count ?? 0;
  const kinds = (name) =>
    Object.fromEntries(['direct', 'small', 'large', 'hot'].map((kind) => [kind, trend(`${name}{kind:${kind}}`)]).filter(([, value]) => value));
  return {
    messages: {
      sentPerSecond: Math.round((count('messages_sent') / seconds) * 100) / 100,
      receivedPerSecond: Math.round((count('messages_received') / seconds) * 10) / 10,
      failed: count('messages_failed'),
      resent: count('messages_resent'),
      readOverRest: count('messages_read_over_rest'),
    },
    deliveryMs: { all: trend('delivery_ms'), ...kinds('delivery_ms') },
    ackMs: { all: trend('ack_ms'), ...kinds('ack_ms') },
    readMarkerMs: trend('marker_ms'),
    connections: { opened: count('connections_opened'), lost: count('connections_lost') },
    generator: { droppedIterations: count('dropped_iterations'), timerDelayMs: trend('generator_lag_ms') },
  };
}

function check(plan, events) {
  const ids = [...new Set(plan.receivers.flat().flatMap(({ conversations }) => conversations.map(({ id }) => id)))];
  const history = new Map(ids.map((id) => [id, []]));
  // What was there before this run was compared then.
  const starts = new Map(plan.receivers.flat().flatMap(({ conversations }) => conversations.map(({ id, after }) => [id, after])));
  const from = ids.map((id) => `('${id}'::uuid, ${starts.get(id)})`).join(',');
  for (const line of sql(`SELECT m.conversation_id, m.seq, m.id, m.content #>> '{0,text}'
       FROM messaging.messages m JOIN (VALUES ${from}) AS run (id, after) ON run.id = m.conversation_id AND m.seq > run.after
      ORDER BY m.conversation_id, m.seq`)) {
    const [conversation, seq, id, ...text] = line.split(' ');
    history.get(conversation).push({ seq: Number(seq), id, text: text.join(' ') });
  }
  const result = reconcile(events, history);
  // Somebody to whom nobody has written has nothing to show.
  const written = new Set(
    plan.receivers
      .flat()
      .filter(({ conversations }) => conversations.some(({ id }) => history.get(id).length > 0))
      .map(({ device }) => device),
  );
  result.problems.notLive = result.problems.notLive.filter(({ receiver, connected }) => !connected || written.has(receiver));
  return result;
}

const [command, ...rest] = process.argv.slice(2);
if (command === 'start') start();
else if (command === 'run') await run(rest);
else {
  console.error('Usage: node tests/Load/load.mjs start | run [options]');
  process.exitCode = 2;
}
