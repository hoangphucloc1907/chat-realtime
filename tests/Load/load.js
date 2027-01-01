// The load of QS-001, QS-002, QS-010 and QS-019 (performance-and-chaos-plan §2): many devices that receive over the
// WebSocket, and senders. Run by tests/Load/load.mjs with k6, which writes the plan. Every time is taken with one clock:
// that of this machine.
import exec from 'k6/execution';
import http from 'k6/http';
import { sleep } from 'k6';
import { Counter, Trend } from 'k6/metrics';
import { clearInterval, setInterval, setTimeout } from 'k6/timers';
import { WebSocket } from 'k6/websockets';
// The same function as in the browser (ADR-0018), as in chat.js.
import { applyMessages } from '../../web/src/sync/core/messages.ts';

const { API, REALTIME, ORIGIN } = __ENV;
const plan = JSON.parse(open('/out/plan.json'));
const SECONDS = Number(__ENV.SECONDS);
/** What is sent before counts neither for the times nor for the rates. */
const WARM_UP = Number(__ENV.WARM_UP);
const RAMP = Number(__ENV.RAMP);
const SETTLE = 15;
const SEND_FROM = RAMP + 5;
const COUNT_FROM = SEND_FROM + WARM_UP;
/** Longer than a request may take, so that the devices look for the last time after the last message was stored. */
const LAST_REQUEST = 12;
const LAST_LOOK = COUNT_FROM + SECONDS + SETTLE + LAST_REQUEST;
const isQuiet = __ENV.ACTIVITY === 'off';
const PING = 25_000;
/** The web client tells at most once a second what has arrived (realtime-protocol §5). */
const REPORT = 1_000;

/** From the moment in which a device begins to send until another one has the message. */
const delivery = new Trend('delivery_ms', true);
/** From the same moment until the server has confirmed it. */
const ack = new Trend('ack_ms', true);
/** From `mark_read` on one device until `read_marker` on the other one (QS-019). */
const marker = new Trend('marker_ms', true);
/** How late a timer of this generator fires: if it is slow itself, all the times above are too long. */
const lag = new Trend('generator_lag_ms', true);
const counters = {
  sent: new Counter('messages_sent'),
  failed: new Counter('messages_failed'),
  resent: new Counter('messages_resent'),
  received: new Counter('messages_received'),
  frames: new Counter('frames_received'),
  opened: new Counter('connections_opened'),
  lost: new Counter('connections_lost'),
  caughtUp: new Counter('messages_read_over_rest'),
};

const MOST_SENDERS = 500;
const rate = (exec, perSecond) => ({
  executor: 'constant-arrival-rate',
  exec,
  rate: perSecond,
  timeUnit: '1s',
  startTime: `${SEND_FROM}s`,
  duration: `${WARM_UP + SECONDS}s`,
  preAllocatedVUs: Math.min(MOST_SENDERS, Math.max(20, perSecond)),
  // Beyond that k6 leaves messages out, and the run does not count. Each has a JavaScript machine of its own: without a
  // limit a wrong number takes all the memory of the computer.
  maxVUs: Math.min(MOST_SENDERS, Math.max(40, perSecond * 5)),
  gracefulStop: `${SETTLE}s`,
});
const kinds = ['direct', 'small', 'large', ...(plan.hot ? ['hot'] : [])];
export const options = {
  scenarios: {
    receive: {
      executor: 'per-vu-iterations',
      exec: 'receive',
      vus: plan.receivers.length,
      iterations: 1,
      maxDuration: `${LAST_LOOK + 120}s`,
    },
    send: rate('send', Number(__ENV.RATE)),
    ...(plan.hot && { hot: rate('sendHot', plan.hot.rate) }),
  },
  // They never fail: k6 shows a part of a metric in its summary only when something is said about it.
  thresholds: Object.fromEntries(
    kinds.flatMap((kind) => ['delivery_ms', 'ack_ms'].map((name) => [`${name}{kind:${kind}}`, ['max>=0']])),
  ),
  summaryTrendStats: ['count', 'avg', 'med', 'p(95)', 'p(99)', 'max'],
  setupTimeout: '10s',
};

const write = (event) => console.log(JSON.stringify(event));
const authorize = ({ user, device }) => ({ Authorization: `Bearer dev.${user}.${device}` });
const uuid = () => crypto.randomUUID();
const pick = (list) => list[Math.floor(Math.random() * list.length)];
/** About as long as a short sentence. */
const FILLER = 'x'.repeat(60);

export function send() {
  const dice = Math.random();
  const kind = dice < 0.7 ? 'direct' : dice < 0.95 ? 'small' : 'large';
  sendTo(pick(plan.conversations[kind]), kind);
}
export const sendHot = () => sendTo(plan.hot, 'hot');

function sendTo({ id: conversation, online }, kind) {
  const sender = pick(online);
  const isCounted = exec.instance.currentTestRunDuration >= COUNT_FROM * 1_000;
  const client_msg_id = uuid();
  const start = Date.now();
  write({ event: 'try', client_msg_id });
  const text = `${start} ${isCounted ? 1 : 0} ${kind} ${client_msg_id} ${FILLER}`;
  const body = JSON.stringify({ client_msg_id, type: 'text', content: [{ type: 'text', text }] });
  // As the send queue of the web client: the same message again until the server has it (ADR-0008).
  for (let attempt = 1; attempt <= 10; attempt++) {
    const answer = http.post(`${API}/v1/conversations/${conversation}/messages`, body, {
      headers: { ...authorize(sender), 'Content-Type': 'application/json' },
      timeout: '10s',
      tags: { name: 'send' },
    });
    if (answer.status === 200 || answer.status === 201) {
      const { seq, id } = answer.json();
      write({ event: 'ack', conversation, seq, client_msg_id, id, at: Date.now() });
      if (isCounted) {
        ack.add(Date.now() - start, { kind });
        counters.sent.add(1);
      }
      return;
    }
    if (isCounted) counters.resent.add(1);
    sleep(Math.random() * Math.min(4, 0.5 * 2 ** attempt));
  }
  counters.failed.add(1);
}

/** Many devices in one VU, because each VU has a JavaScript machine of its own in the memory. */
export function receive() {
  const mine = plan.receivers[exec.scenario.iterationInTest];
  const devices = mine.map(createDevice);
  devices.forEach((device) => setTimeout(device.connect, Math.random() * RAMP * 1_000));
  let due = Date.now() + 1_000;
  const clock = setInterval(() => {
    lag.add(Math.max(0, Date.now() - due));
    due = Date.now() + 1_000;
  }, 1_000);
  const elapsed = exec.instance.currentTestRunDuration;
  setTimeout(() => {
    clearInterval(clock);
    devices.forEach((device) => device.finish());
  }, LAST_LOOK * 1_000 - elapsed);
}

function createDevice(me) {
  const receiver = me.device;
  const headers = authorize(me);
  const threads = new Map();
  /** Where another device of the same person has read to, and when it said so. */
  const marks = plan.pairs.includes(me.user) ? marksOf(me.user) : null;
  const unreported = new Map();
  let n = 0;
  let isDone = false;
  let failures = 0;
  let socket = null;
  let isLive = false;

  for (const { id, after } of me.conversations) {
    threads.set(id, { held: { joinedAt: after, first: null, last: after, hasOlder: false }, waiting: new Map() });
    write({ event: 'join', receiver, conversation: id, after });
  }

  function apply(conversation, incoming) {
    const thread = threads.get(conversation);
    const known = new Map([...thread.waiting.values()].map(({ seq, mod_seq }) => [seq, mod_seq]));
    const { held, put, gapAfter } = applyMessages(thread.held, known, incoming);
    for (const message of put) if (message.seq > thread.held.last) thread.waiting.set(message.seq, message);
    for (let seq = thread.held.last + 1; seq <= held.last; seq++) {
      const { id } = thread.waiting.get(seq);
      thread.waiting.delete(seq);
      write({ event: 'show', receiver, n: ++n, conversation, seq, id, live: isLive });
      if (!isLive) counters.caughtUp.add(1);
    }
    thread.held = held;
    return gapAfter !== null;
  }

  function get(route) {
    for (;;) {
      const answer = http.get(API + route, { headers, timeout: '10s', tags: { name: 'read' } });
      if (answer.status === 200) return answer.json();
      if (answer.status !== 429) return null;
      sleep(Number(answer.headers['Retry-After'] ?? 1));
    }
  }

  function catchUp(conversation) {
    let after = threads.get(conversation).held.last;
    for (;;) {
      const page = get(`/v1/conversations/${conversation}/messages?after_seq=${after}&limit=100`);
      if (page === null) return false;
      apply(conversation, page.items);
      if (!page.has_more_after || page.items.length === 0) return true;
      after = page.items[page.items.length - 1].seq;
    }
  }
  /** As after an interruption (F05): the heads of all conversations first, then only what is missing. */
  function catchUpAll() {
    const inbox = get('/v1/sync/inbox');
    if (inbox === null) return false;
    return inbox.items
      .filter(({ id, head }) => threads.has(id) && head.last_seq > threads.get(id).held.last)
      .map(({ id }) => catchUp(id))
      .every(Boolean);
  }

  /** As the web client: messages that overtake each other arrive within this time (realtime-protocol §7). */
  function lookLater(conversation) {
    const thread = threads.get(conversation);
    if (thread.isLooking) return;
    thread.isLooking = true;
    setTimeout(() => {
      thread.isLooking = false;
      if (thread.waiting.size > 0) catchUp(conversation);
    }, 300);
  }

  function connect() {
    if (isDone) return;
    const opened = new WebSocket(`${REALTIME}?ticket=dev.${me.user}.${me.device}`, 'chatcore.v1', {
      headers: { Origin: ORIGIN },
    });
    socket = opened;
    const timers = [];
    const say = (type, data) => {
      if (opened.readyState === 1) opened.send(JSON.stringify({ v: 1, type, id: uuid(), data }));
    };
    opened.onopen = () =>
      say('hello', { client: { name: 'k6', version: '1.0.0' }, capabilities: ['receipts.v1', 'presence.v1'] });
    opened.onmessage = ({ data }) => {
      const now = Date.now();
      const frame = JSON.parse(data);
      counters.frames.add(1);
      if (frame.type === 'message.new') {
        const { message } = frame.data;
        const conversation = message.conversation_id;
        if (!threads.has(conversation)) return;
        if (message.sender_id === me.user) {
          // Writing is reading (BR-013), so no `read_marker` follows for what came before.
          marks?.delete(conversation);
          unreported.delete(conversation);
        }
        const [start, isCounted, kind] = message.content[0].text.split(' ');
        if (isCounted === '1') {
          delivery.add(now - Number(start), { kind });
          counters.received.add(1);
        }
        isLive = true;
        const isMissing = apply(conversation, [message]);
        isLive = false;
        if (isMissing) lookLater(conversation);
        if (message.sender_id !== me.user) unreported.set(conversation, threads.get(conversation).held.last);
      } else if (frame.type === 'read_marker' && marks !== null) {
        const mark = marks.get(frame.data.conversation_id);
        if (mark === undefined || mark.by === receiver || frame.data.last_read_seq < mark.seq) return;
        marker.add(now - mark.at);
        marks.delete(frame.data.conversation_id);
      } else if (frame.type === 'hello_ok') {
        failures = 0;
        counters.opened.add(1);
        write({ event: 'open', receiver });
        if (!isQuiet) say('activity', { state: 'visible' });
        if (me.peers.length > 0) say('presence_subscribe', { user_ids: me.peers });
        timers.push(
          setInterval(() => say('ping', {}), PING),
          setInterval(() => report(say), REPORT),
        );
        if (n > 0) catchUpAll();
      } else if (frame.type === 'resync_required') catchUpAll();
    };
    opened.onclose = () => {
      timers.forEach(clearInterval);
      if (isDone || socket !== opened) return;
      counters.lost.add(1);
      setTimeout(connect, Math.random() * Math.min(5_000, 1_000 * 2 ** failures++));
    };
    opened.onerror = () => undefined; // onclose follows.
  }

  function report(say) {
    if (unreported.size === 0) return;
    const items = [...unreported].slice(0, 50).map(([conversation_id, seq]) => ({ conversation_id, seq }));
    for (const { conversation_id, seq } of items) {
      unreported.delete(conversation_id);
      // One device of each person reads. Of a second one, if there is any, it is measured when it learns that.
      if (!me.reads) continue;
      if (marks !== null && !marks.has(conversation_id))
        marks.set(conversation_id, { seq, at: Date.now(), by: receiver });
      say('mark_read', { conversation_id, seq });
    }
    if (!me.reads) say('ack_delivered', { items });
  }

  function finish() {
    if (!catchUpAll()) {
      setTimeout(finish, 2_000);
      return;
    }
    isDone = true;
    write({ event: 'end', receiver });
    socket?.close(1000);
  }
  return { connect, finish };
}

const allMarks = new Map();
function marksOf(user) {
  if (!allMarks.has(user)) allMarks.set(user, new Map());
  return allMarks.get(user);
}

export function handleSummary({ metrics, state }) {
  return { '/out/summary.json': JSON.stringify({ metrics, seconds: state.testRunDurationMs / 1_000 }) };
}
