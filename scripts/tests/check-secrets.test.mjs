// Proves that the hook stops a commit with a secret and never shows it. The values are random and made up at run time.
import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { createHash, randomBytes } from 'node:crypto';
import { once } from 'node:events';
import {
  chmodSync,
  cpSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from 'node:fs';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { before, test } from 'node:test';
import { archives } from '../gitleaks.mjs';
import { getReleaseTool } from '../release-tool.mjs';

const root = path.resolve(import.meta.dirname, '../..');
const script = path.join(root, 'scripts/check-secrets.mjs');
// Without the variables that git sets for a hook, or the test would change the repository that is being committed to.
const env = Object.fromEntries(
  Object.entries(process.env).filter(([name]) => !name.startsWith('GIT_')),
);
const run = (cwd, command, args, more = {}) => {
  const { status, stdout, stderr } = spawnSync(command, args, {
    cwd,
    encoding: 'utf8',
    env: { ...env, ...more },
  });
  return { status, output: stdout + stderr };
};
const madeUp = () => `ghp_${randomBytes(18).toString('hex')}`;

/** A clone with the hook and the scripts of this repository. */
function createRepo(t) {
  const repo = mkdtempSync(path.join(tmpdir(), 'check-secrets-'));
  t.after(() => rmSync(repo, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }));
  for (const file of [
    '.githooks',
    '.gitleaks.toml',
    'scripts/check-secrets.mjs',
    'scripts/gitleaks.mjs',
    'scripts/release-tool.mjs',
  ])
    cpSync(path.join(root, file), path.join(repo, file), { recursive: true });
  chmodSync(path.join(repo, '.githooks/pre-commit'), 0o755);
  const git = (...args) =>
    run(repo, 'git', ['-c', 'user.name=t', '-c', 'user.email=t@example.test', ...args]);
  git('init', '-q');
  // The program that this clone has downloaded already.
  cpSync(tools, path.join(repo, '.git/chat-core-tools'), { recursive: true });
  assert.equal(run(repo, process.execPath, ['scripts/check-secrets.mjs', '--install']).output, '');
  git('add', '-A');
  assert.deepEqual(git('commit', '-qm', 'clean'), { status: 0, output: '' });
  const write = (file, text) => writeFileSync(path.join(repo, file), text);
  return { repo, git, write, commits: () => git('rev-list', '--count', 'HEAD').output.trim() };
}

let tools;
before(() => {
  const { status, output } = run(root, process.execPath, [script]);
  assert.equal(status, 0, output);
  const common = run(root, 'git', ['rev-parse', '--git-common-dir']).output.trim();
  tools = path.join(path.resolve(root, common), 'chat-core-tools');
});

test('a commit with a secret is stopped, also with -a or a path, and the secret is never shown', (t) => {
  const { git, write, commits } = createRepo(t);
  const [first, second] = [madeUp(), madeUp()];
  write('settings.txt', 'nothing\n');
  git('add', '.');
  assert.equal(git('commit', '-qm', 'more').status, 0);
  // Two in one line: hiding only the one that was found would show the other.
  write('settings.txt', `nothing\ntoken = "${first}" # was "${second}"\n`);

  assert.equal(git('commit', '-qm', 'x').status, 1); // Nothing is staged.
  for (const args of [['-a'], ['settings.txt']]) {
    const { status, output } = git('commit', '-qm', 'x', ...args);
    assert.equal(status, 1);
    assert.match(
      output,
      /Commit stopped: this looks like a secret\.\n {2}settings\.txt:2 \(github-pat\)/,
    );
    assert.ok(!output.includes(first) && !output.includes(second));
  }
  git('add', '.');
  assert.match(git('commit', '-qm', 'x').output, /looks like a secret/);
  assert.equal(commits(), '2');
});

test('settings of git that change its diff do not hide a secret', (t) => {
  const { git, write } = createRepo(t);
  write('settings.txt', `token = "${madeUp()}"\n`);
  git('add', '.');
  for (const name of ['color.ui', 'color.diff', 'diff.noprefix', 'diff.mnemonicPrefix']) {
    const value = name.startsWith('color') ? 'always' : 'true';
    git('config', name, value);
    assert.match(git('commit', '-qm', 'x').output, /looks like a secret/, name);
    git('config', '--unset', name);
  }
  // Settings of the command line reach the hook in another way.
  assert.match(git('-c', 'color.ui=always', 'commit', '-qm', 'x').output, /looks like a secret/);
});

test('a secret in the name of a file is not shown either', (t) => {
  const { git, write } = createRepo(t);
  const secret = madeUp();
  write(`${secret}.txt`, `token = "${secret}"\n`);
  git('add', '.');
  const { status, output } = git('commit', '-qm', 'x');
  assert.equal(status, 1);
  assert.ok(!output.includes(secret));
  assert.match(output, /ghp_…\.txt:1 \(github-pat\)/);
});

test('a program that has disappeared from the cache is provided again', async (t) => {
  const cache = mkdtempSync(path.join(tmpdir(), 'release-tool-'));
  t.after(() => rmSync(cache, { recursive: true, force: true }));
  mkdirSync(path.join(cache, 'x-1'));
  writeFileSync(path.join(cache, 'x-1/README.md'), 'left by a virus scanner');
  const program = process.platform === 'win32' ? 'x.exe' : 'x';
  writeFileSync(path.join(cache, program), 'program');
  execFileSync('tar', ['-czf', 'x.tar.gz', program], { cwd: cache });
  const content = readFileSync(path.join(cache, 'x.tar.gz'));
  const server = createServer((_, response) => response.end(content)).listen(0, '127.0.0.1');
  t.after(() => server.close());
  await once(server, 'listening');
  const url = `http://127.0.0.1:${server.address().port}`;
  const hash = createHash('sha256').update(content).digest('hex');
  const platform = `${process.platform}-${process.arch}`;
  const found = await getReleaseTool('x', '1', { [platform]: [url, hash] }, cache);
  assert.equal(readFileSync(found, 'utf8'), 'program');
});

test('the exceptions of CI count', (t) => {
  const { git, write } = createRepo(t);
  write('rfc6455.txt', 'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\n');
  git('add', '.');
  assert.deepEqual(git('commit', '-qm', 'x'), { status: 0, output: '' });
});

test('a scan that cannot run stops the commit and says so', (t) => {
  const { repo, git, write } = createRepo(t);
  write('new.txt', 'x');
  git('add', '.');
  // As without a network: the program is not there and the download fails.
  rmSync(path.join(repo, '.git/chat-core-tools'), { recursive: true });
  const source = readFileSync(path.join(repo, 'scripts/gitleaks.mjs'), 'utf8');
  write('scripts/gitleaks.mjs', source.replaceAll('https://github.com', 'http://127.0.0.1:1'));
  const { status, output } = git('commit', '-qm', 'x');
  assert.equal(status, 1);
  assert.match(output, /the secret scan could not run, so nothing was checked\.\nCannot download/);

  write('.gitleaks.toml', 'not toml');
  write('scripts/gitleaks.mjs', source);
  cpSync(tools, path.join(repo, '.git/chat-core-tools'), { recursive: true });
  assert.match(git('commit', '-qm', 'x').output, /the secret scan could not run/);
});

test('installing it leaves other hooks of the user alone', (t) => {
  const { repo, git, write } = createRepo(t);
  assert.equal(git('config', 'core.hooksPath').output.trim(), '.githooks');
  git('config', 'core.hooksPath', 'mine');
  assert.match(
    run(repo, process.execPath, ['scripts/check-secrets.mjs', '--install']).output,
    /core\.hooksPath is mine/,
  );
  assert.equal(git('config', 'core.hooksPath').output.trim(), 'mine');

  // With core.hooksPath git no longer looks into this folder.
  git('config', '--unset', 'core.hooksPath');
  mkdirSync(path.join(repo, '.git/hooks'), { recursive: true });
  write('.git/hooks/pre-push', '#!/bin/sh\n');
  assert.match(
    run(repo, process.execPath, ['scripts/check-secrets.mjs', '--install']).output,
    /\.git\/hooks has pre-push/,
  );
  assert.equal(git('config', 'core.hooksPath').output, '');
});

test('the program is the one of CI', () => {
  const workflow = readFileSync(path.join(root, '.github/workflows/ci.yml'), 'utf8');
  const [url, hash] = archives['linux-x64'];
  assert.ok(workflow.includes(`GITLEAKS: ${url}\n`));
  assert.ok(workflow.includes(`GITLEAKS_SHA256: ${hash}\n`));
});
