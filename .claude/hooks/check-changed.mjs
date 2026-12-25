// Stop hook: runs the build, lint, test and documentation checks for the parts of the repo that changed since they last passed.
// Exit code 2 sends the output back to Claude. State is kept in .claude/.cache/ (ignored by git).
import { execFileSync, spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { summarize } from './summarize-failure.mjs';

const root = path.resolve(import.meta.dirname, '../..');
const stateFile = path.join(root, '.claude/.cache/check-changed.json');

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
    paths: ['web', 'docs/03-design/ui/design.md'],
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
      '.claude/hooks/summarize-failure.mjs',
      'docs/03-design/contracts',
      'redocly.yaml',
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

function run(command) {
  return new Promise((resolve) => {
    let output = '';
    const child = spawn(command, { cwd: root, shell: true });
    child.stdout.on('data', (chunk) => (output += chunk));
    child.stderr.on('data', (chunk) => (output += chunk));
    child.on('error', (error) => resolve({ code: 1, output: String(error) }));
    child.on('close', (code) => resolve({ code, output }));
  });
}

async function check(commands) {
  for (const command of commands) {
    const { code, output } = await run(command);
    if (code !== 0) return `$ ${command} (exit ${code})\n${summarize(output)}`;
  }
  return null;
}

function readJson(read) {
  try {
    return JSON.parse(read());
  } catch {
    return {};
  }
}

const input = readJson(() => readFileSync(0, 'utf8'));
const state = readJson(() => readFileSync(stateFile, 'utf8'));

const results = await Promise.all(
  Object.entries(parts).map(async ([name, { paths, commands }]) => {
    const current = fingerprint(paths);
    const last = state[name] ?? {};
    if (last.passed === current) return null;
    // Already reported and nothing changed since: let Claude stop, so it can ask the user.
    if (input.stop_hook_active && last.failed === current) return { name, repeated: true };
    const error = await check(commands);
    state[name] = error ? { ...last, failed: current } : { passed: current };
    return error ? { name, error } : null;
  }),
);

mkdirSync(path.dirname(stateFile), { recursive: true });
writeFileSync(stateFile, JSON.stringify(state, null, 2));

const failures = results.filter((result) => result?.error);
const repeated = results.filter((result) => result?.repeated);
if (failures.length > 0) {
  console.error(failures.map(({ name, error }) => `Check failed: ${name}\n${error}`).join('\n\n'));
  process.exitCode = 2;
} else if (repeated.length > 0) {
  const names = repeated.map(({ name }) => name).join(', ');
  console.log(JSON.stringify({ systemMessage: `Checks still fail: ${names}` }));
}
