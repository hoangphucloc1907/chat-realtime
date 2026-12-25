// Stop hook: runs the build, lint, test and documentation checks for the parts of the repo that changed since they last passed.
// Exit code 2 sends the output back to Claude. State is kept in .claude/.cache/ (ignored by git).
// `node .claude/hooks/check-changed.mjs --report` runs the same checks during a turn and prints their numbers. The Stop
// hook then skips the parts that passed, so nobody runs a suite by hand and has the hook repeat it.
import { execFileSync, spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdirSync, readFileSync, realpathSync, rmSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { findNumbers, summarize } from './summarize-failure.mjs';

// As Windows spells it: VS Code starts the hook in c:\…, and Vitest finds no tests when the drive letter is a small one.
const root = realpathSync.native(path.resolve(import.meta.dirname, '../..'));
const stateFile = path.join(root, '.claude/.cache/check-changed.json');
const lockFile = path.join(root, '.claude/.cache/check-changed.lock');
const isReport = process.argv.includes('--report');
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
    commands: [
      'dotnet build ChatCore.slnx --nologo -v quiet',
      'dotnet format ChatCore.slnx --verify-no-changes',
      'dotnet test --solution ChatCore.slnx --no-build',
    ],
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

function fingerprint(paths) {
  const files = execFileSync(
    'git',
    ['ls-files', '-co', '--exclude-standard', '-z', '--', ...paths],
    { cwd: root, encoding: 'utf8' },
  )
    .split('\0')
    .filter(Boolean);
  const hash = createHash('sha256');
  for (const file of [...new Set(files)].sort()) {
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
  const git = (...args) =>
    execFileSync('git', args, { cwd: root, encoding: 'utf8', stdio: 'pipe' });
  try {
    git('merge-base', '--is-ancestor', 'HEAD', 'origin/dev');
    return git('status', '--porcelain') === '';
  } catch {
    return false;
  }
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
  for (const command of commands) {
    const { code, output } = await run(command);
    if (isOutOfTime) return { unfinished: command };
    if (code !== 0) return { error: `$ ${command} (exit ${code})\n${summarize(output)}` };
    numbers.push(...findNumbers(output));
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

async function checkPart([name, { paths, commands }]) {
  const current = fingerprint(paths);
  const last = state[name] ?? {};
  if (last.passed === current) return { name, numbers: last.numbers, isEarlier: true };
  // Already reported and nothing changed since: let Claude stop, so it can ask the user.
  if (input.stop_hook_active && last.failed === current) return { name, repeated: true };
  const result = await check(commands);
  // At once, so that a part that has passed counts even if another one does not finish.
  if (result.error) save(name, { ...last, failed: current });
  else if (result.numbers) save(name, { passed: current, numbers: result.numbers });
  return { name, ...result };
}

if (isUnchangedDev()) {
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
    for (const { name, numbers, isEarlier } of results.filter(
      (result) => result.numbers || result.isEarlier,
    )) {
      const source = isEarlier ? ' (earlier, same files)' : '';
      console.log([`${name}: passed${source}`, ...(numbers ?? [])].join('\n  '));
    }
  }
  if (failures.length > 0) {
    console.error(
      [...failures.map(({ name, error }) => `Check failed: ${name}\n${error}`), ...warnings].join(
        '\n\n',
      ),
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
