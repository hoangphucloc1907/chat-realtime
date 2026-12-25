// Proves that the Stop hook names every failed .NET test, however long the output is. Run: node --test "scripts/tests/*.test.mjs"
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { summarize } from '../../.claude/hooks/summarize-failure.mjs';

const log =
  '  {"timestamp":"2026-12-25T05:02:36Z","level":"Information","message":"Now listening"}\n';
const failed = (name, reason) => `failed ${name} (1m 53s 970ms)
  from C:\\repo\\tests\\A.dll (net10.0|x64)
  ${reason}
    at ChatCore.A.B() in C:\\repo\\A.cs:12
    at ChatCore.A.C() in C:\\repo\\A.cs:13
`;
const end = `
Test run summary: Failed!
  total: 452
  failed: 2
`;

test('names and reasons of the failed tests come first and survive a long log', () => {
  const output =
    failed(
      'ChatCore.OutboxTests.Killing_the_relay',
      'Timed out waiting until every event is consumed',
    ) +
    log.repeat(500) +
    failed(
      'ChatCore.SendTests.Sends(text: "a (b)")',
      'Assert.Equal() Failure\n  Expected: 1\n  Actual:   2',
    ) +
    log.repeat(500) +
    end;

  const lines = summarize(output).split('\n');

  assert.deepEqual(lines.slice(0, 3), [
    '2 failed test(s):',
    '- ChatCore.OutboxTests.Killing_the_relay',
    '- ChatCore.SendTests.Sends(text: "a (b)")',
  ]);
  const text = lines.join('\n');
  assert.match(text, /Timed out waiting until every event is consumed\n +at ChatCore\.A\.B\(\)/);
  assert.match(text, /Expected: 1\n +Actual: +2/);
  assert.doesNotMatch(text, /A\.C\(\)/, 'one line of the stack is enough');
  assert.match(text, /failed: 2$/);
  assert.ok(text.length < 6000);
});

test('many failures: every name is there, reasons as far as they fit', () => {
  const names = Array.from({ length: 200 }, (_, index) => `ChatCore.Tests.Case_${index}`);
  const text = summarize(names.map((name) => failed(name, 'x'.repeat(900))).join('') + end);
  for (const name of names) assert.ok(text.includes(`- ${name}\n`), name);
  assert.match(text, /reasons? left out/);
  assert.ok(text.length < 200 * 40 + 8000);
});

test('colours do not hide a test, and other output keeps its end', () => {
  assert.match(
    summarize(`\u001b[31mfailed\u001b[0m A.B \u001b[90m(3ms)\u001b[0m\n  Broken\n`),
    /- A\.B\n/,
  );
  const text = summarize(`${'x'.repeat(9000)}\nerror CS1002: ; expected`);
  assert.ok(text.endsWith('error CS1002: ; expected'));
  assert.equal(text.length, 4000);
});
