// Proves that no CI job can be left out of the required check `ci-ok`. Run: node --test "scripts/tests/*.test.mjs"
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';
import { test } from 'node:test';

const root = path.resolve(import.meta.dirname, '../..');
const { parse } = createRequire(path.join(root, 'web/package.json'))('yaml');
const { jobs } = parse(readFileSync(path.join(root, '.github/workflows/ci.yml'), 'utf8'));
const { 'ci-ok': summary, ...others } = jobs;

test('ci-ok waits for every other job and runs even when one fails', () => {
  assert.deepEqual([...summary.needs].sort(), Object.keys(others).sort());
  assert.equal(summary.if, 'always()');
  assert.ok(summary.steps[0].run.includes(`length == ${summary.needs.length} `));
});
test('no job or step may fail silently', () => {
  for (const [name, job] of Object.entries(jobs)) {
    for (const part of [job, ...job.steps]) assert.ok(!('continue-on-error' in part), name);
  }
});
