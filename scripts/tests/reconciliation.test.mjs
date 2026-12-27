// Proves that the reconciliation tool finds every kind of fault and reports nothing for a clean run (STORY-0307).
import assert from 'node:assert/strict';
import { describe, test } from 'node:test';
import { describeResult, isClean, readEvents, reconcile } from '../reconciliation.mjs';

const id = (conversation, seq) => `${conversation}-${seq}`;

/** Two conversations of 20 messages; two receivers show both, one of them joins late. */
function createRun() {
  const history = new Map();
  const events = [];
  for (const conversation of ['c1', 'c2']) {
    history.set(
      conversation,
      Array.from({ length: 20 }, (_, index) => ({ seq: index + 1, id: id(conversation, index + 1) })),
    );
    for (const { seq } of history.get(conversation)) {
      events.push({
        event: 'ack',
        conversation,
        seq,
        id: id(conversation, seq),
        client_msg_id: `k${conversation}${seq}`,
        at: 1000 + seq,
      });
    }
  }
  for (const [receiver, after] of [
    ['r1', 0],
    ['r2', 5],
  ]) {
    let n = 0;
    for (const conversation of ['c1', 'c2']) {
      events.push({ event: 'join', receiver, conversation, after });
      for (let seq = after + 1; seq <= 20; seq++) {
        events.push({ event: 'show', receiver, n: ++n, conversation, seq, id: id(conversation, seq) });
      }
    }
    events.push({ event: 'end', receiver });
  }
  return { history, events };
}
const show = (events, receiver, conversation, seq) =>
  events.find(
    (each) =>
      each.event === 'show' && each.receiver === receiver && each.conversation === conversation && each.seq === seq,
  );
/** The kinds of problems with their number. */
const found = ({ problems }) =>
  Object.fromEntries(
    Object.entries(problems)
      .filter(([, list]) => list.length > 0)
      .map(([kind, list]) => [kind, list.length]),
  );

test('a clean run reports nothing, in whatever order the lines were written', () => {
  const { history, events } = createRun();
  for (const order of [events, events.toReversed()]) {
    const result = reconcile(order, history);
    assert.deepEqual(found(result), {});
    assert.ok(isClean(result));
    assert.deepEqual(result.counts, { acknowledged: 40, stored: 40, shown: 70, receivers: 2, conversations: 2 });
  }
});

const faults = {
  'lost: confirmed, but not in the history': [
    { lost: 1, gapsInHistory: 1 },
    ({ history }) => history.get('c1').splice(9, 1),
  ],
  'lost: the last ones, as after a restore from a backup': [
    { lost: 3 },
    ({ history }) => history.get('c2').splice(17, 3),
  ],
  'lost: another message has its seq': [
    { lost: 1, wrongContent: 2 },
    ({ history }) => (history.get('c1')[9].id = 'other'),
  ],
  'duplicated: repeated and stored twice': [
    { storedTwice: 1 },
    ({ events }) => (events.find(({ event, seq }) => event === 'ack' && seq === 7).client_msg_id = 'kc18'),
  ],
  'duplicated: shown twice': [
    { shownTwice: 1 },
    ({ events }) => events.push({ ...show(events, 'r1', 'c1', 4), n: 999 }),
  ],
  'out of order: two change places': [
    { outOfOrder: 1 },
    ({ events }) => {
      const [a, b] = [show(events, 'r1', 'c2', 8), show(events, 'r1', 'c2', 9)];
      [a.n, b.n] = [b.n, a.n];
    },
  ],
  'a hole in what somebody sees': [
    { notShown: 1 },
    ({ events }) => events.splice(events.indexOf(show(events, 'r2', 'c1', 12)), 1),
  ],
  'the end never arrives': [
    { notShown: 2 },
    ({ events }) => {
      for (const seq of [19, 20]) events.splice(events.indexOf(show(events, 'r2', 'c2', seq)), 1);
    },
  ],
  'somebody sees nothing at all': [
    { notShown: 20 },
    ({ events }) => {
      for (let seq = 1; seq <= 20; seq++) events.splice(events.indexOf(show(events, 'r1', 'c1', seq)), 1);
    },
  ],
  'a receiver that stopped early': [
    { unfinished: 1 },
    ({ events }) =>
      events.splice(
        events.findIndex(({ event }) => event === 'end'),
        1,
      ),
  ],
};
describe('faults', () => {
  for (const [name, [expected, inject]] of Object.entries(faults)) {
    test(name, () => {
      const run = createRun();
      inject(run);
      const result = reconcile(run.events, run.history);
      assert.deepEqual(found(result), expected);
      assert.equal(isClean(result), false);
      assert.match(describeResult(result), /^FAIL/m);
    });
  }
});

test('a run in which nothing happened proves nothing', () => {
  assert.equal(isClean(reconcile([], new Map())), false);
});

test('the lost ones are named with the time of their confirmation', () => {
  const { history, events } = createRun();
  history.get('c2').splice(17, 3);
  const text = describeResult(reconcile(events, history));
  assert.match(text, /from 1970-01-01T00:00:01\.018Z to 1970-01-01T00:00:01\.020Z/);
  assert.match(text, /"seq":19/);
});

test('lines of k6 are skipped, a line that was cut off is an error', () => {
  const { events } = createRun();
  const text = ['INFO[0000] starting', ...events.map((event) => JSON.stringify(event)), ''].join('\n');
  assert.deepEqual(readEvents(text), events);
  assert.throws(() => readEvents(text.slice(0, -5)), /not complete/);
});
