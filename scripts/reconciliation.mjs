// Compares what clients were promised and what they have shown with what the server has (test-strategy §4, RV-023).
// Pure functions; scripts/reconcile.mjs feeds them.

/**
 * What the clients of a run have written, one JSON object per line:
 * - `try`: a sender begins with a message: client_msg_id; `refuse`: the server does not want it: client_msg_id, status
 * - `ack`: the server has confirmed a message: conversation, seq, client_msg_id, id, at (ms)
 * - `join`: a receiver shows this conversation from after this seq on: receiver, conversation, after
 * - `open`: the gateway has welcomed a receiver: receiver
 * - `show`: it shows a message, in the order in which it does: receiver, n (counts up), conversation, seq, id, and whether
 *   it came as an event of the WebSocket (`live`) or was read over REST
 * - `end`: it has read to the end after the last message was sent: receiver
 *
 * @typedef {{ conversation: string, seq: number, client_msg_id: string, id: string, at: number }} Ack
 */

/** Other lines, such as those of k6 itself, are not ours. A line of ours that is cut off is an error. */
export function readEvents(text) {
  const events = [];
  for (const line of text.split('\n')) {
    if (!line.startsWith('{"event":')) continue;
    try {
      events.push(JSON.parse(line));
    } catch {
      throw new Error(`The results are not complete: ${line.slice(0, 80)}`);
    }
  }
  return events;
}

/**
 * @param events of readEvents()
 * @param {Map<string, { seq: number, id: string, text?: string }[]>} history all messages of every conversation, read
 * after the run. Every message of a run has a text of its own.
 */
export function reconcile(events, history) {
  const acks = events.filter(({ event }) => event === 'ack');
  const stored = new Map();
  for (const [conversation, messages] of history) {
    for (const { seq, id } of messages) stored.set(`${conversation} ${seq}`, id);
  }

  // KPI-13: confirmed, but not there any more, or there is something else in its place.
  const lost = acks.filter(({ conversation, seq, id }) => stored.get(`${conversation} ${seq}`) !== id);

  // KPI-18 at the server: one message of a client, repeated because no answer came, was stored twice.
  const byKey = new Map();
  for (const ack of acks) byKey.set(ack.client_msg_id, (byKey.get(ack.client_msg_id) ?? new Set()).add(ack.id));
  const storedTwice = [...byKey].filter(([, ids]) => ids.size > 1).map(([client_msg_id]) => ({ client_msg_id }));

  // The server gives every seq once and without a gap (INV-10).
  const gapsInHistory = [];
  for (const [conversation, messages] of history) {
    const seqs = messages.map(({ seq }) => seq).sort((a, b) => a - b);
    seqs.forEach((seq, index) => {
      const expected = index === 0 ? seq : seqs[index - 1] + 1;
      if (seq !== expected) gapsInHistory.push({ conversation, after: seqs[index - 1], next: seq });
    });
  }

  // The same at the server, when the first answer never arrived: nobody but the history knows of the first one.
  for (const [conversation, messages] of history) {
    const seqOf = new Map();
    for (const { seq, text } of messages) {
      if (text === undefined) continue;
      if (seqOf.has(text)) storedTwice.push({ conversation, seq: seqOf.get(text), again: seq });
      else seqOf.set(text, seq);
    }
  }

  const shownTwice = []; // KPI-18
  const outOfOrder = []; // KPI-19
  const notShown = []; // KPI-19: a hole in what somebody sees, or the end is missing.
  const wrongContent = [];
  const shownOnly = [];
  const shows = events.filter(({ event }) => event === 'show').sort((a, b) => a.n - b.n);
  const byReader = Map.groupBy(shows, ({ receiver, conversation }) => `${receiver} ${conversation}`);
  const joins = events.filter(({ event }) => event === 'join');
  for (const { receiver, conversation, after } of joins) {
    const seen = new Set();
    let last = after;
    for (const { seq, id } of byReader.get(`${receiver} ${conversation}`) ?? []) {
      const what = { receiver, conversation, seq };
      if (seen.has(seq)) shownTwice.push(what);
      else if (seq < last) outOfOrder.push({ ...what, after: last });
      seen.add(seq);
      last = Math.max(last, seq);
      const real = stored.get(`${conversation} ${seq}`);
      if (real === undefined) shownOnly.push(what);
      else if (real !== id) wrongContent.push(what);
    }
    for (const { seq } of history.get(conversation) ?? []) {
      if (seq > after && !seen.has(seq)) notShown.push({ receiver, conversation, seq });
    }
  }

  // Without these nothing would be proven, however good the other numbers look.
  const ended = new Set(events.filter(({ event }) => event === 'end').map(({ receiver }) => receiver));
  const receivers = [...new Set(joins.map(({ receiver }) => receiver))];
  const opened = new Set(events.filter(({ event }) => event === 'open').map(({ receiver }) => receiver));
  const live = new Set(shows.filter((show) => show.live).map(({ receiver }) => receiver));
  // They have read everything over REST in the end, so all the other numbers would look good.
  const notLive = receivers
    .filter((receiver) => !opened.has(receiver) || !live.has(receiver))
    .map((receiver) => ({ receiver, connected: opened.has(receiver) }));
  const unfinished = receivers.filter((receiver) => !ended.has(receiver)).map((receiver) => ({ receiver }));
  const refused = events
    .filter(({ event }) => event === 'refuse')
    .map(({ client_msg_id, status }) => ({ client_msg_id, status }));
  const nothing = acks.length === 0 || shows.length === 0 ? [{ acks: acks.length, shown: shows.length }] : [];

  return {
    counts: {
      tried: events.filter(({ event }) => event === 'try').length,
      acknowledged: acks.length,
      stored: stored.size,
      shown: shows.length,
      receivers: ended.size,
      conversations: history.size,
    },
    problems: {
      lost,
      storedTwice,
      gapsInHistory,
      shownTwice,
      outOfOrder,
      notShown,
      wrongContent,
      shownOnly,
      notLive,
      refused,
      unfinished,
      nothing,
    },
  };
}

export const isClean = ({ problems }) => Object.values(problems).every((list) => list.length === 0);

/** For people: numbers, and the first few of every kind of problem. IDs only, never content. */
export function describeResult(result) {
  const { counts, problems } = result;
  const names = {
    lost: 'KPI-13 confirmed, but not in the history',
    storedTwice: 'KPI-18 one message stored more than once',
    shownTwice: 'KPI-18 shown twice',
    outOfOrder: 'KPI-19 shown out of order',
    notShown: 'KPI-19 in the history, but never shown',
    gapsInHistory: 'INV-10 gap in the history',
    wrongContent: 'another message shown than the one stored',
    shownOnly: 'shown, but not in the history',
    notLive: 'receiver without a single message over the WebSocket',
    refused: 'refused by the server',
    unfinished: 'receiver did not get to its end',
    nothing: 'nothing was sent or shown',
  };
  const lines = [
    `${counts.acknowledged} confirmed, ${counts.stored} stored in ${counts.conversations} conversations, ` +
      `${counts.shown} shown by ${counts.receivers} receivers`,
  ];
  // Not lost: the sender was never told that they are there, and would try again.
  const open = counts.tried - counts.acknowledged - problems.refused.length;
  if (open > 0) lines.push(`note ${open} never confirmed until the end of the run`);
  for (const [kind, name] of Object.entries(names)) {
    lines.push(`${problems[kind].length === 0 ? 'ok  ' : 'FAIL'} ${problems[kind].length} ${name}`);
    for (const item of problems[kind].slice(0, 5)) lines.push(`       ${JSON.stringify(item)}`);
    if (problems[kind].length > 5) lines.push(`       … and ${problems[kind].length - 5} more`);
  }
  // For a restore from a backup (QS-008b): between which moments the lost ones were confirmed.
  if (problems.lost.length > 0) {
    const times = problems.lost.map(({ at }) => at).sort((a, b) => a - b);
    lines.push(`Lost ones were confirmed from ${iso(times[0])} to ${iso(times.at(-1))}`);
  }
  return lines.join('\n');
}
const iso = (milliseconds) => new Date(milliseconds).toISOString();
