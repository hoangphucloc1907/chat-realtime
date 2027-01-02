// Proves when the Stop hook checks, what it remembers and what it says. Each test has a small repo in which only the part
// "docs" has files to check, with a script that behaves as the test wants.
import assert from 'node:assert/strict';
import { execFileSync, spawn, spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { once } from 'node:events';
import {
  chmodSync,
  cpSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { setTimeout as wait } from 'node:timers/promises';
import { findNumbers } from '../../.claude/hooks/summarize-failure.mjs';

const hooks = path.resolve(import.meta.dirname, '../../.claude/hooks');
// Notes that it ran, then does what docs/behaviour.md says.
const docsCheck = `
import { appendFileSync, readFileSync, writeFileSync } from 'node:fs';
import { spawn } from 'node:child_process';
appendFileSync('.claude/runs', 'x');
const behaviour = readFileSync('docs/behaviour.md', 'utf8').trim();
if (behaviour === 'fail') { console.log('broken link'); process.exit(1); }
if (behaviour === 'hang') {
  spawn(process.execPath, ['-e', "setTimeout(() => require('fs').writeFileSync('.claude/survivor', ''), 4000)"]);
  setTimeout(() => {}, 60000);
}
if (behaviour === 'where') { console.log('in ' + process.cwd()); process.exit(1); }
if (behaviour === 'env') { console.log('reuse off: ' + process.env.MSBUILDDISABLENODEREUSE); process.exit(1); }
if (behaviour === 'numbers') console.log('\\u2139 tests 3\\n\\u2139 pass 3\\n\\u2139 fail 0');
`;

function createRepo(t, behaviour) {
  const root = mkdtempSync(path.join(tmpdir(), 'check-changed-'));
  t.after(() => rmSync(root, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }));
  const git = (...args) =>
    execFileSync('git', ['-c', 'user.name=t', '-c', 'user.email=t@example.test', ...args], {
      cwd: root,
      stdio: 'pipe',
    });
  const write = (file, text) => {
    mkdirSync(path.dirname(path.join(root, file)), { recursive: true });
    writeFileSync(path.join(root, file), text);
  };
  cpSync(hooks, path.join(root, '.claude/hooks'), { recursive: true });
  write('.gitignore', '.claude\n');
  write('docs/behaviour.md', behaviour);
  write('scripts/check-docs.mjs', docsCheck);
  git('init', '-q');
  git('add', '-A');
  git('commit', '-qm', 'x');
  // The other parts have passed: no files, or only the script above.
  const none = createHash('sha256').digest('hex');
  const script = createHash('sha256')
    .update('scripts/check-docs.mjs')
    .update(docsCheck)
    .digest('hex');
  const state = { backend: none, web: none, migrations: script, contracts: none };
  write(
    '.claude/.cache/check-changed.json',
    JSON.stringify(
      Object.fromEntries(Object.entries(state).map(([name, passed]) => [name, { passed }])),
    ),
  );
  return {
    root,
    git,
    write,
    runs: () =>
      existsSync(path.join(root, '.claude/runs'))
        ? readFileSync(path.join(root, '.claude/runs'), 'utf8').length
        : 0,
    hook: ({ args = [], input = {}, limit = 60, path: bin } = {}) => {
      // Windows may spell it Path.
      const name = Object.keys(process.env).find((key) => key.toUpperCase() === 'PATH');
      const { status, stdout, stderr } = spawnSync(
        process.execPath,
        ['.claude/hooks/check-changed.mjs', ...args],
        {
          cwd: root,
          encoding: 'utf8',
          input: JSON.stringify(input),
          env: {
            ...process.env,
            ...(bin && { [name]: `${bin}${path.delimiter}${process.env[name]}` }),
            CHECK_LIMIT_SECONDS: String(limit),
          },
        },
      );
      return { status, stdout, stderr };
    },
  };
}

test('what has passed is not checked again before a file changes', (t) => {
  const repo = createRepo(t, 'pass');
  assert.deepEqual(repo.hook(), { status: 0, stdout: '', stderr: '' });
  repo.hook();
  assert.equal(repo.runs(), 1);
  repo.write('docs/new.md', 'x');
  repo.hook();
  assert.equal(repo.runs(), 2);
});

test('a report during the turn saves the Stop hook the work and gives the numbers, also later', (t) => {
  const repo = createRepo(t, 'numbers');
  assert.match(
    repo.hook({ args: ['--report'] }).stdout,
    /docs: passed\n {2}node --test: 3 total, 3 passed, 0 failed/,
  );
  assert.equal(repo.hook().status, 0);
  assert.match(
    repo.hook({ args: ['--report'] }).stdout,
    /docs: passed \(earlier, same files\)\n {2}node --test: 3 total/,
  );
  assert.equal(repo.runs(), 1);
});

test('a failure goes back to Claude once, and then only to the user', (t) => {
  const repo = createRepo(t, 'fail');
  const first = repo.hook();
  assert.equal(first.status, 2);
  assert.match(first.stderr, /Check failed: docs\n[^]*broken link/);
  const second = repo.hook({ input: { stop_hook_active: true } });
  assert.equal(second.status, 0);
  assert.deepEqual(JSON.parse(second.stdout), { systemMessage: 'Checks still fail: docs' });
});

test('builds leave no idle MSBuild processes behind', (t) => {
  assert.match(createRepo(t, 'env').hook().stderr, /reuse off: 1/);
});

test('pulled files of dev are not checked, but a change or a commit of our own is', (t) => {
  const repo = createRepo(t, 'fail');
  repo.git('update-ref', 'refs/remotes/origin/dev', 'HEAD');
  assert.equal(repo.hook().status, 0);
  assert.equal(repo.runs(), 0);

  repo.write('docs/new.md', 'x');
  assert.equal(repo.hook().status, 2);
  repo.git('add', '-A');
  repo.git('commit', '-qm', 'y');
  assert.equal(repo.hook().status, 2);
});

test('out of time: it says so, does not count as passed, and leaves nothing running', async (t) => {
  const repo = createRepo(t, 'hang');
  const { status, stdout } = repo.hook({ limit: 2 });
  assert.equal(status, 0);
  assert.match(
    JSON.parse(stdout).systemMessage,
    /^Not finished after 2 s, so not checked: docs \(node scripts/,
  );
  await wait(4000);
  assert.equal(existsSync(path.join(repo.root, '.claude/survivor')), false);
  assert.equal(repo.hook({ args: ['--report'], limit: 2 }).status, 1);
  assert.equal(repo.runs(), 2);
});

test(
  'the checks run in the folder as Windows spells it',
  { skip: process.platform !== 'win32' },
  (t) => {
    const repo = createRepo(t, 'where');
    const small = repo.root[0].toLowerCase() + repo.root.slice(1);
    const { stderr } = spawnSync(
      process.execPath,
      [path.join(small, '.claude/hooks/check-changed.mjs')],
      {
        cwd: small,
        encoding: 'utf8',
        input: '{}',
      },
    );
    assert.match(stderr, /in [A-Z]:/);
  },
);

test('the Stop hook leaves the work to a report that is still running, but not to one that was killed', async (t) => {
  const repo = createRepo(t, 'hang');
  const report = spawn(process.execPath, ['.claude/hooks/check-changed.mjs', '--report'], {
    cwd: repo.root,
    env: { ...process.env, CHECK_LIMIT_SECONDS: '4' },
    stdio: 'ignore',
  });
  const ended = once(report, 'exit');
  while (repo.runs() === 0) await wait(50);

  const { status, stdout } = repo.hook({ limit: 4 });
  assert.equal(status, 0);
  assert.match(JSON.parse(stdout).systemMessage, /running already/);
  assert.equal(repo.runs(), 1);

  assert.deepEqual(await ended, [1, null]); // Out of time.
  repo.write('docs/behaviour.md', 'pass');
  repo.write(
    '.claude/.cache/check-changed.lock',
    JSON.stringify({ pid: report.pid, at: Date.now() }),
  );
  assert.deepEqual(repo.hook(), { status: 0, stdout: '', stderr: '' });
  assert.equal(repo.runs(), 2);
  assert.equal(existsSync(path.join(repo.root, '.claude/.cache/check-changed.lock')), false);
});

test('the limit of the hook is shorter than the one of Claude Code', () => {
  const settings = JSON.parse(readFileSync(path.join(hooks, '../settings.json'), 'utf8'));
  const source = readFileSync(path.join(hooks, 'check-changed.mjs'), 'utf8');
  const limit = Number(/CHECK_LIMIT_SECONDS \?\? (\d+)/.exec(source)[1]);
  assert.ok(limit + 30 <= settings.hooks.Stop[0].hooks[0].timeout);
});

test('the numbers of each test runner are found', () => {
  assert.deepEqual(
    findNumbers(
      'Test run summary: Passed!\r\n  total: 773\r\n  failed: 0\r\n  succeeded: 773\r\n  skipped: 0\r\n',
    ),
    ['dotnet test: 773 total, 773 passed, 0 failed, 0 skipped'],
  );
  assert.deepEqual(findNumbers(' Test Files  5 passed (5)\n      Tests  53 passed (53)\n'), [
    'Vitest: 53 passed (53)',
  ]);
  assert.deepEqual(findNumbers('All matched files use Prettier code style!'), []);
});

// The backend part, with a `dotnet` that only notes what it was asked to do.
function createBackendRepo(t) {
  const repo = createRepo(t, 'pass');
  const tests = 'tests/ChatCore.IntegrationTests/';
  repo.write(`${tests}MuteTests.cs`, 'public sealed class MuteTests { [Fact] }\n');
  repo.write(`${tests}OtherTests.cs`, 'public sealed class OtherTests { [Fact] }\n');
  repo.write('src/Platform/Core.cs', 'x\n');
  repo.write('migrations/0001.sql', 'x\n');
  repo.write(
    'bin/fake.mjs',
    `
import { appendFileSync, existsSync } from 'node:fs';
appendFileSync('.claude/dotnet', process.argv.slice(2).join(' ') + '\\n');
if (process.argv[2] === 'test' && existsSync('.claude/broken')) process.exit(1);
`,
  );
  repo.write('bin/dotnet.cmd', '@node "%~dp0fake.mjs" %*\n');
  repo.write('bin/dotnet', '#!/bin/sh\nexec node "$(dirname "$0")/fake.mjs" "$@"\n');
  chmodSync(path.join(repo.root, 'bin/dotnet'), 0o755);
  // Of no interest here, and it would look for tests of the scripts.
  repo.write('scripts/tests/empty.test.mjs', '');
  repo.git('add', '-A');
  repo.git('commit', '-qm', 'base');
  repo.git('update-ref', 'refs/remotes/origin/dev', 'HEAD');
  const log = path.join(repo.root, '.claude/dotnet');
  return {
    ...repo,
    tests,
    /** What `dotnet test` was asked to run, sorted: some of it runs at the same time. */
    check: (...args) => {
      rmSync(log, { force: true });
      const result = repo.hook({ args, path: path.join(repo.root, 'bin') });
      const lines = existsSync(log) ? readFileSync(log, 'utf8').trim().split('\n') : [];
      return { ...result, tests: lines.filter((line) => line.startsWith('test ')).sort() };
    },
  };
}
const only = (name) => [
  `test --project tests/ChatCore.IntegrationTests --no-build --filter-class ChatCore.IntegrationTests.${name}`,
];
const every = [
  'test --project tests/ChatCore.IntegrationTests --no-build --filter-trait Process=accounts',
  'test --solution ChatCore.slnx --no-build --filter-not-trait Process=accounts',
];

test('backend: only what changed since the last run that passed', (t) => {
  const repo = createBackendRepo(t);
  repo.write('migrations/0001.sql', 'y\n');
  assert.deepEqual(repo.check().tests, every);
  repo.write(`${repo.tests}MuteTests.cs`, 'public sealed class MuteTests { [Fact] /* y */ }\n');
  assert.deepEqual(repo.check().tests, only('MuteTests'));
  assert.deepEqual(repo.check().tests, []);
  repo.write('migrations/0001.sql', 'x\n'); // Back to the file of dev is a change as well.
  assert.deepEqual(repo.check().tests, every);
});

test('backend: a failure keeps its files in the scope until they pass', (t) => {
  const repo = createBackendRepo(t);
  repo.write(`${repo.tests}MuteTests.cs`, 'public sealed class MuteTests { [Fact] /* y */ }\n');
  repo.write('.claude/broken', '');
  const failed = repo.check();
  assert.equal(failed.status, 2);
  assert.match(failed.stderr, /Check failed: backend \(only MuteTests; CI runs the rest\)/);
  rmSync(path.join(repo.root, '.claude/broken'));
  repo.write(`${repo.tests}OtherTests.cs`, 'public sealed class OtherTests { [Fact] /* y */ }\n');
  assert.match(repo.check().tests[0], /MuteTests --filter-class .*OtherTests$/);
});

test('backend: after a newer dev everything in which the branch differs counts again', (t) => {
  const repo = createBackendRepo(t);
  repo.write(`${repo.tests}MuteTests.cs`, 'public sealed class MuteTests { [Fact] /* y */ }\n');
  repo.git('add', '-A');
  repo.git('commit', '-qm', 'own');
  assert.deepEqual(repo.check().tests, only('MuteTests'));
  repo.git('checkout', '-q', 'origin/dev');
  repo.write('src/Platform/Core.cs', 'from dev\n');
  repo.git('commit', '-qam', 'dev');
  repo.git('update-ref', 'refs/remotes/origin/dev', 'HEAD');
  repo.git('checkout', '-q', '-');
  repo.git('merge', '-q', '--no-edit', 'origin/dev');
  assert.deepEqual(repo.check().tests, only('MuteTests'));
});

test('backend: --full runs every test, once, and nothing to compare with runs every test', (t) => {
  const repo = createBackendRepo(t);
  repo.write(`${repo.tests}MuteTests.cs`, 'public sealed class MuteTests { [Fact] /* y */ }\n');
  assert.match(repo.check('--report').stdout, /backend: passed\n {2}only MuteTests; CI runs the/);
  assert.deepEqual(repo.check('--full').tests, every);
  assert.deepEqual(repo.check('--full').tests, []);
  repo.git('update-ref', '-d', 'refs/remotes/origin/dev');
  repo.write(`${repo.tests}MuteTests.cs`, 'public sealed class MuteTests { [Fact] /* z */ }\n');
  assert.deepEqual(repo.check().tests, every);
});
