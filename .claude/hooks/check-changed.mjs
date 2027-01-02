// Stop hook: runs the build, lint, test and documentation checks for the parts of the repo that changed since they last passed.
// Exit code 2 sends the output back to Claude. State is kept in .claude/.cache/ (ignored by git).
// `node .claude/hooks/check-changed.mjs --report` runs the same checks during a turn and prints their numbers. The Stop
// hook then skips the parts that passed, so nobody runs a suite by hand and has the hook repeat it.
// For the backend only the tests of what changed since the last run that passed (backend-scope.mjs); `--full` is a report
// with all of them.
import { execFileSync, spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdirSync, readFileSync, realpathSync, rmSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { describe, findCommands, findScope } from './backend-scope.mjs';
import { findNumbers, summarize } from './summarize-failure.mjs';

// As Windows spells it: VS Code starts the hook in c:\…, and Vitest finds no tests when the drive letter is a small one.
const root = realpathSync.native(path.resolve(import.meta.dirname, '../..'));
const stateFile = path.join(root, '.claude/.cache/check-changed.json');
const lockFile = path.join(root, '.claude/.cache/check-changed.lock');
const isFull = process.argv.includes('--full');
const isReport = isFull || process.argv.includes('--report');
// Shorter than the timeout in .claude/settings.json: whoever is stopped from outside can neither save nor say anything.
const limitSeconds = Number(process.env.CHECK_LIMIT_SECONDS ?? 840);

const parts = {
  backend: {
    paths: [
      'src',
      'tests',
      'migrations',
      'deploy/postgres',
      'docs/03-design/contracts',
      'ChatCore.slnx',
      'Directory.Build.props',
      'Directory.Packages.props',
      'BannedSymbols.txt',
      '.editorconfig',
      'global.json',
    ],
    isScoped: true,
  },
  web: {
    paths: ['web', 'docs/03-design/ui/design.md', 'tests/StateConvergence'],
    commands: [
      'npm --prefix web run build',
      'npm --prefix web test',
      'npm --prefix web run format:check',
    ],
  },
  migrations: {
    paths: [
      'migrations',
      'scripts/*.mjs',
      'scripts/contract-severity.txt',
      'scripts/tests',
      '.claude/hooks',
      '.claude/settings.json',
      '.githooks',
      '.gitleaks.toml',
      '.github/workflows/ci.yml',
      'docs/03-design/contracts',
      'redocly.yaml',
      'web/src/api/generated',
      'web/package-lock.json',
    ],
    commands: ['node --test "scripts/tests/*.test.mjs"'],
  },
  contracts: {
    paths: [
      'docs/03-design/contracts',
      'redocly.yaml',
      'scripts/contracts.mjs',
      'scripts/generate-api-types.mjs',
      'web/src/api/generated',
      'web/package-lock.json',
    ],
    commands: [
      'npm --prefix web run lint:contracts',
      'node scripts/check-contract-changes.mjs',
      'node scripts/generate-api-types.mjs --check',
    ],
  },
  docs: {
    paths: ['*.md', 'docs', 'scripts/check-docs.mjs'],
    commands: ['node scripts/check-docs.mjs'],
  },
};

const git = (...args) =>
  execFileSync('git', args, { cwd: root, encoding: 'utf8', stdio: 'pipe', maxBuffer: 2 ** 26 });
const listFiles = (...args) =>
  [
    ...new Set(
      git(...args)
        .split('\0')
        .filter(Boolean),
    ),
  ].sort();
const findFiles = (paths) =>
  listFiles('ls-files', '-co', '--exclude-standard', '-z', '--', ...paths);

function fingerprint(files) {
  const hash = createHash('sha256');
  for (const file of files) {
    hash.update(file);
    try {
      hash.update(readFileSync(path.join(root, file)));
    } catch {
      hash.update('deleted');
    }
  }
  return hash.digest('hex');
}

/** After pulling dev: CI has checked these files already. */
function isUnchangedDev() {
  try {
    git('merge-base', '--is-ancestor', 'HEAD', 'origin/dev');
    return git('status', '--porcelain') === '';
  } catch {
    return false;
  }
}

/** Where the branch left dev. CI has checked that commit. */
function findBase() {
  try {
    return git('merge-base', 'HEAD', 'origin/dev').trim();
  } catch {
    return undefined;
  }
}

/** Since the last run that passed. After taking over a newer dev: everything in which the branch differs from it. */
function findChanged(paths, hashes, base, last) {
  if (last.files && last.base === base) {
    const all = new Set([...Object.keys(hashes), ...Object.keys(last.files)]);
    return [...all].filter((file) => hashes[file] !== last.files[file]).sort();
  }
  const differing = listFiles('diff', '--no-renames', '--name-only', '-z', base, '--', ...paths);
  const added = listFiles('ls-files', '-o', '--exclude-standard', '-z', '--', ...paths);
  return [...differing, ...added];
}

/** What to run for the backend, and what to remember of it when it passes. */
function planBackend(paths, files, last) {
  const base = findBase();
  const hashes = Object.fromEntries(files.map((file) => [file, fingerprint([file])]));
  let scope;
  if (isFull) scope = { all: '--full' };
  else if (!base) scope = { all: 'origin/dev, which is not there to compare with' };
  else scope = findScope(root, findChanged(paths, hashes, base, last));
  return {
    commands: findCommands(scope),
    scope: describe(scope),
    memory: { base, files: hashes, isFull: Boolean(scope.all) },
  };
}

/**
 * Two runs in one folder break each other's builds. A report in the background may go on after the end of the turn; its
 * result reaches Claude by itself, so the Stop hook leaves the work to it. Files changed since then are checked next time.
 */
function lock() {
  mkdirSync(path.dirname(lockFile), { recursive: true });
  for (let attempt = 0; attempt < 2; attempt++) {
    try {
      writeFileSync(lockFile, JSON.stringify({ pid: process.pid, at: Date.now() }), { flag: 'wx' });
      process.on('exit', () => rmSync(lockFile, { force: true }));
      return true;
    } catch (error) {
      if (error.code !== 'EEXIST') throw error;
      const { pid, at } = readJson(() => readFileSync(lockFile, 'utf8'));
      // Left behind by a run that was killed. The time is for an ID that another program has got since.
      if (isAlive(pid) && Date.now() - at < (limitSeconds + 60) * 1000) return false;
      rmSync(lockFile, { force: true });
    }
  }
  return false;
}

function isAlive(pid) {
  try {
    return process.kill(pid, 0);
  } catch {
    return false;
  }
}

const children = new Set();
let isOutOfTime = false;

function run(command) {
  return new Promise((resolve) => {
    let output = '';
    const child = spawn(command, {
      cwd: root,
      shell: true,
      // Or every build leaves about 15 idle processes with 1.6 GB for 15 minutes, in each session. Costs 5 s per build.
      env: { ...process.env, MSBUILDDISABLENODEREUSE: '1' },
      stdio: ['ignore', 'pipe', 'pipe'],
      detached: process.platform !== 'win32', // A process group of its own, so that all of it can be stopped.
    });
    children.add(child);
    child.stdout.on('data', (chunk) => (output += chunk));
    child.stderr.on('data', (chunk) => (output += chunk));
    child.on('error', (error) => resolve({ code: 1, output: String(error) }));
    child.on('close', (code) => {
      children.delete(child);
      resolve({ code, output });
    });
  });
}

/** With everything the commands have started, or the tests would go on in the background. */
function stopAll() {
  isOutOfTime = true;
  for (const { pid } of children) {
    try {
      if (process.platform === 'win32')
        execFileSync('taskkill', ['/pid', String(pid), '/T', '/F'], { stdio: 'ignore' });
      else process.kill(-pid, 'SIGKILL');
    } catch {
      // It has just ended by itself.
    }
  }
}

async function check(commands) {
  const numbers = [];
  for (const step of commands) {
    const group = [step].flat();
    const results = await Promise.all(group.map(run));
    if (isOutOfTime) return { unfinished: group.join('; ') };
    const errors = results.flatMap(({ code, output }, index) =>
      code === 0 ? [] : [`$ ${group[index]} (exit ${code})\n${summarize(output)}`],
    );
    if (errors.length > 0) return { error: errors.join('\n\n') };
    numbers.push(...results.flatMap(({ output }) => findNumbers(output)));
  }
  return { numbers };
}

function readJson(read) {
  try {
    return JSON.parse(read());
  } catch {
    return {};
  }
}

// By hand there is no input, and reading it would wait for the keyboard.
const input = isReport ? {} : readJson(() => readFileSync(0, 'utf8'));
const state = readJson(() => readFileSync(stateFile, 'utf8'));

function save(name, result) {
  state[name] = result;
  mkdirSync(path.dirname(stateFile), { recursive: true });
  writeFileSync(stateFile, JSON.stringify(state, null, 2));
}

async function checkPart([name, { paths, commands, isScoped }]) {
  const files = findFiles(paths);
  const current = fingerprint(files);
  const last = state[name] ?? {};
  const isEnough = !isFull || !isScoped || last.isFull;
  if (last.passed === current && isEnough)
    return { name, numbers: last.numbers, scope: last.scope, isEarlier: true };
  // Already reported and nothing changed since: let Claude stop, so it can ask the user.
  if (input.stop_hook_active && last.failed === current) return { name, repeated: true };
  const plan = isScoped ? planBackend(paths, files, last) : { commands };
  const { scope } = plan;
  const result = await check(plan.commands);
  // At once, so that a part that has passed counts even if another one does not finish.
  if (result.error) save(name, { ...last, failed: current });
  else if (result.numbers)
    save(name, { passed: current, numbers: result.numbers, scope, ...plan.memory });
  return { name, scope, ...result };
}

if (!isFull && isUnchangedDev()) {
  if (isReport)
    console.log('Nothing to check: these are the files of origin/dev, which CI has checked.');
} else if (!lock()) {
  const message = 'These checks are running already in this folder; their result counts.';
  console.log(isReport ? message : JSON.stringify({ systemMessage: message }));
  if (isReport) process.exitCode = 1;
} else {
  const timer = setTimeout(stopAll, limitSeconds * 1000);
  const results = await Promise.all(Object.entries(parts).map(checkPart));
  clearTimeout(timer);
  report(results);
}

function report(results) {
  const failures = results.filter(({ error }) => error);
  const warnings = [
    ...results.filter(({ repeated }) => repeated).map(({ name }) => `Checks still fail: ${name}`),
    ...results
      .filter(({ unfinished }) => unfinished)
      .map(
        ({ name, unfinished }) =>
          `Not finished after ${limitSeconds} s, so not checked: ${name} (${unfinished})`,
      ),
  ];
  if (isReport) {
    for (const { name, numbers, scope, isEarlier } of results.filter(
      (result) => result.numbers || result.isEarlier,
    )) {
      const source = isEarlier ? ' (earlier, same files)' : '';
      console.log(
        [`${name}: passed${source}`, ...(scope ? [scope] : []), ...(numbers ?? [])].join('\n  '),
      );
    }
  }
  if (failures.length > 0) {
    console.error(
      [
        ...failures.map(
          ({ name, scope, error }) =>
            `Check failed: ${name}${scope ? ` (${scope})` : ''}\n${error}`,
        ),
        ...warnings,
      ].join('\n\n'),
    );
    process.exitCode = 2;
  } else if (warnings.length > 0) {
    // The user sees this. It does not send Claude back to work, which would only start the same checks again.
    console.log(
      isReport ? warnings.join('\n') : JSON.stringify({ systemMessage: warnings.join('\n') }),
    );
    if (isReport) process.exitCode = 1;
  }
}
