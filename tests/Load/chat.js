// Clients for the reconciliation tool (test-strategy §4): some send, others receive over the WebSocket and show what they
// get by the rules of the web client. Run by scripts/reconcile.mjs with k6; every line is described in
// scripts/reconciliation.mjs. Message texts are numbers, and nothing but IDs is written.
import exec from 'k6/execution';
import http from 'k6/http';
import { sleep } from 'k6';
import { Counter, Trend } from 'k6/metrics';
import { clearInterval, setInterval, setTimeout } from 'k6/timers';
import { WebSocket } from 'k6/websockets';
// The same functions as in the browser, so that a mistake in them shows here (ADR-0018).
import { applyMessages } from '../../web/src/sync/core/messages.ts';

const { API, REALTIME, ORIGIN, FAULT } = __ENV;
// conversations, senders, receivers: { user, device }. From a file, because a command line would be too short for many.
const plan = JSON.parse(open('/out/plan.json'));
const SECONDS = Number(__ENV.SECONDS);
const RATE = Number(__ENV.RATE);
/** After the last message: time for retries, repairs (ADR-0005 §6: 5 s) and the last look. */
const SETTLE_SECONDS = Number(__ENV.SETTLE_SECONDS);

/** Longer than any request, so that the receivers look for the last time after the last message was stored. */
const LAST_REQUEST_SECONDS = 12;
const END_SECONDS = 5 + SECONDS + SETTLE_SECONDS + LAST_REQUEST_SECONDS;

const resent = new Counter('messages_resent');
const delay = new Trend('stored_to_shown_ms', true);

export const options = {
  scenarios: {
    receive: {
      executor: 'per-vu-iterations',
      exec: 'receive',
      vus: plan.receivers.length,
      iterations: 1,
      maxDuration: `${END_SECONDS + 60}s`,
    },
    send: {
      executor: 'constant-arrival-rate',
      exec: 'send',
      rate: RATE,
      timeUnit: '1s',
      duration: `${SECONDS}s`,
      startTime: '5s', // The receivers are connected by then.
      preAllocatedVUs: Math.max(10, RATE),
      maxVUs: Math.max(20, RATE * 5),
      gracefulStop: `${SETTLE_SECONDS}s`,
    },
  },
  summaryTrendStats: ['med', 'p(95)', 'p(99)', 'max'],
};

const write = (event) => console.log(JSON.stringify(event));
const authorize = ({ user, device }) => ({ Authorization: `Bearer dev.${user}.${device}` });
const uuid = () => crypto.randomUUID();

export function send() {
  const number = exec.scenario.iterationInTest;
  const sender = plan.senders[number % plan.senders.length];
  // All senders write into the same conversation before the next one has its turn, so that they meet there.
  const conversation = plan.conversations[Math.floor(number / plan.senders.length) % plan.conversations.length];
  const client_msg_id = uuid();
  write({ event: 'try', client_msg_id });
  const body = JSON.stringify({ client_msg_id, type: 'text', content: [{ type: 'text', text: String(number) }] });
  // As the send queue of the web client: the same message again until the server has it (ADR-0008).
  for (let attempt = 1; attempt <= 30; attempt++) {
    const answer = http.post(`${API}/v1/conversations/${conversation}/messages`, body, {
      headers: { ...authorize(sender), 'Content-Type': 'application/json' },
      timeout: '10s',
    });
    if (answer.status === 200 || answer.status === 201) {
      const { seq, id } = answer.json();
      write({ event: 'ack', conversation, seq, client_msg_id, id, at: Date.now() });
      return;
    }
    // Only the api itself can refuse a message. While no api is there, the proxy answers 404 with a page of its own.
    const isRefusal = answer.status >= 400 && answer.status < 500 && ![401, 408, 429].includes(answer.status);
    if (isRefusal && String(answer.headers['Content-Type']).startsWith('application/problem+json')) {
      write({ event: 'refuse', client_msg_id, status: answer.status });
      return;
    }
    resent.add(1);
    sleep(Math.random() * Math.min(4, 0.5 * 2 ** attempt));
  }
}

export function receive() {
  const me = plan.receivers[exec.scenario.iterationInTest];
  const receiver = me.device;
  const headers = authorize(me);
  const threads = new Map();
  let n = 0;
  let isDone = false;
  let failures = 0;
  let socket = null;

  const read = (conversation, after) => {
    const answer = http.get(`${API}/v1/conversations/${conversation}/messages?after_seq=${after}&limit=100`, {
      headers,
      timeout: '10s',
    });
    return answer.status === 200 ? answer.json() : null;
  };

  let isLive = false;
  function show(conversation, message) {
    write({ event: 'show', receiver, n: ++n, conversation, seq: message.seq, id: message.id, live: isLive });
    delay.add(Date.now() - Date.parse(message.created_at));
  }

  /** What is new without a gap before it goes on the screen, in the order of seq. Returns whether something is missing. */
  function apply(conversation, incoming) {
    const thread = threads.get(conversation);
    if (FAULT === 'duplicate' && Math.random() < 0.02) incoming.forEach((each) => show(conversation, each));
    if (FAULT === 'reorder') {
      // Shown as it comes, one of them held back.
      const late = thread.late;
      thread.late = incoming.length === 1 && Math.random() < 0.05 && !late ? incoming.pop() : null;
      const fresh = [...incoming, ...(late ? [late] : [])].filter(({ seq }) => !thread.shown.has(seq));
      for (const message of fresh) {
        thread.shown.add(message.seq);
        show(conversation, message);
      }
    }
    const known = new Map([...thread.waiting.values()].map(({ seq, mod_seq }) => [seq, mod_seq]));
    const { held, put, gapAfter } = applyMessages(thread.held, known, incoming);
    for (const message of put) if (message.seq > thread.held.last) thread.waiting.set(message.seq, message);
    for (let seq = thread.held.last + 1; seq <= held.last; seq++) {
      const message = thread.waiting.get(seq);
      thread.waiting.delete(seq);
      const isDropped = FAULT === 'drop' && Math.random() < 0.02;
      if (FAULT !== 'reorder' && !isDropped) show(conversation, message);
    }
    thread.held = held;
    return gapAfter !== null;
  }

  function catchUp(conversation) {
    let after = threads.get(conversation).held.last;
    for (;;) {
      const page = read(conversation, after);
      if (page === null) return false;
      apply(conversation, page.items);
      if (!page.has_more_after || page.items.length === 0) return true;
      // Not from held.last: it cannot get over a gap in the history, and this would never end.
      after = page.items[page.items.length - 1].seq;
    }
  }

  function connect() {
    if (isDone) return;
    // The development token is also a ticket. A real one needs a real session, which ends after minutes without a refresh.
    const address = `${REALTIME}?ticket=dev.${me.user}.${me.device}`;
    const opened = new WebSocket(address, 'chatcore.v1', {
      headers: { Origin: ORIGIN },
    });
    socket = opened;
    let ping;
    const say = (type, data) => opened.send(JSON.stringify({ v: 1, type, id: uuid(), data }));
    opened.onopen = () => say('hello', { client: { name: 'k6', version: '1.0.0' }, capabilities: [] });
    opened.onmessage = ({ data }) => {
      const frame = JSON.parse(data);
      if (frame.type === 'hello_ok' || frame.type === 'resync_required') {
        if (frame.type === 'hello_ok') {
          failures = 0;
          write({ event: 'open', receiver });
          ping = setInterval(() => say('ping', {}), 20_000);
        }
        for (const conversation of threads.keys()) catchUp(conversation);
      } else if (frame.type === 'message.new') {
        const { message } = frame.data;
        const conversation = message.conversation_id;
        if (!threads.has(conversation)) return;
        isLive = true;
        const isMissing = apply(conversation, [message]);
        isLive = false;
        if (isMissing) setTimeout(() => catchUp(conversation), 300);
      }
    };
    opened.onclose = () => {
      clearInterval(ping);
      if (socket === opened) later();
    };
    opened.onerror = () => undefined; // onclose follows.
  }
  function later() {
    if (!isDone) setTimeout(connect, Math.random() * Math.min(5_000, 1_000 * 2 ** failures++));
  }

  for (const conversation of plan.conversations) {
    const page = read(conversation, 0);
    const last = page?.head?.last_seq ?? 0;
    // From here on: what was there before is not part of the run.
    threads.set(conversation, {
      held: { joinedAt: last, first: null, last, hasOlder: false },
      waiting: new Map(),
      shown: new Set(),
      late: null,
    });
    write({ event: 'join', receiver, conversation, after: last });
  }
  connect();
  // The last look, as when somebody comes back to the page.
  const finish = () => {
    const isComplete = [...threads.keys()].map(catchUp).every(Boolean);
    if (!isComplete) {
      setTimeout(finish, 2_000);
      return;
    }
    isDone = true;
    write({ event: 'end', receiver });
    socket?.close(1000);
  };
  setTimeout(finish, END_SECONDS * 1_000);
}
