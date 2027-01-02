// Proves that no CI job can be left out of the required check `ci-ok`, and no backend or browser test out of the jobs. Run: node --test "scripts/tests/*.test.mjs"
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { globSync, readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';
import { test } from 'node:test';
import { findCommands } from '../../.claude/hooks/backend-scope.mjs';
import { findFiles, PARTS } from '../../web/e2e/parts.ts';

const root = path.resolve(import.meta.dirname, '../..');
const { parse } = createRequire(path.join(root, 'web/package.json'))('yaml');
const { jobs } = parse(readFileSync(path.join(root, '.github/workflows/ci.yml'), 'utf8'));
const trait = 'Process=accounts';
const { 'ci-ok': summary, ...others } = jobs;

test('ci-ok waits for every other job and runs even when one fails', () => {
  assert.deepEqual([...summary.needs].sort(), Object.keys(others).sort());
  assert.equal(summary.if, 'always()');
  assert.ok(summary.steps[0].run.includes(`length == ${summary.needs.length} `));
});

test('together the two backend jobs run every test, and so does the hook', () => {
  // Each `dotnet test`, without the number of threads, which differs.
  const read = (commands) =>
    commands
      .flatMap((command) => /dotnet (test .*)/.exec(command)?.[1] ?? [])
      .map((command) => command.replace(/ --max-threads \d+$/, ''))
      .sort();
  const inCi = read(Object.values(jobs).flatMap(({ steps }) => steps.map(({ run = '' }) => run)));
  assert.deepEqual(inCi, [
    `test --project tests/ChatCore.IntegrationTests --no-build --filter-trait ${trait}`,
    `test --solution ChatCore.slnx --no-build --filter-not-trait ${trait}`,
  ]);
  assert.deepEqual(read(findCommands({ all: 'a reason' }).flat()), inCi);

  // Anywhere else the trait could take a test out of both jobs.
  const uses = execFileSync('git', ['grep', '-hF', 'Trait("Process"', '--', 'tests'], {
    cwd: root,
    encoding: 'utf8',
  });
  assert.equal(uses.trim(), `[Trait("${trait.replace('=', '", "')}")]`);
  const accounts = readFileSync(
    path.join(root, 'tests/ChatCore.IntegrationTests/AccountSystem.cs'),
    'utf8',
  );
  assert.match(
    accounts,
    /^\[CollectionDefinition\(nameof\(AccountTests\).*\]\r?\n\[Trait\("Process"/m,
  );
});

test('the parts of the browser job run every file of tests once', () => {
  const { strategy, steps } = jobs.browser;
  // Nothing beside `part`: an `exclude` would leave one out.
  assert.deepEqual(strategy, { 'fail-fast': false, matrix: { part: [...PARTS] } });
  const run = steps.find(({ run = '' }) => run.includes('test:e2e'));
  assert.equal(run.env.CHATCORE_PART, '${{ matrix.part }}');
  assert.ok(!('if' in run));
  // Two parts with the same name would fail to upload, or replace the pictures of each other.
  const upload = steps.find(({ uses = '' }) => uses.startsWith('actions/upload-artifact@'));
  assert.ok(upload.with.name.endsWith('-${{ matrix.part }}'));

  const cwd = path.join(root, 'web/e2e');
  const filesOf = (part) => {
    const { testMatch, testIgnore } = findFiles(part);
    for (const name of [...testMatch, ...testIgnore])
      assert.notEqual(globSync(name, { cwd }).length, 0, `${name} does not exist`);
    const ignored = globSync(testIgnore, { cwd });
    return globSync(testMatch, { cwd }).filter((file) => !ignored.includes(file));
  };
  const all = globSync('**/*.e2e.ts', { cwd }).sort();
  assert.deepEqual(PARTS.flatMap(filesOf).sort(), all);
  assert.deepEqual(filesOf().sort(), all);
  assert.throws(() => findFiles('tab'), /CHATCORE_PART knows/);
});

test('no job or step may fail silently', () => {
  for (const [name, job] of Object.entries(jobs)) {
    for (const part of [job, ...job.steps]) assert.ok(!('continue-on-error' in part), name);
  }
});
