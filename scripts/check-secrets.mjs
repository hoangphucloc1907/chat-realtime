// Looks for secrets in what is about to be committed (ADR-0021 item 5), with the version and the rules of CI. Called by
// .githooks/pre-commit. It names the rule, the file and the line, never the value.
// `node scripts/check-secrets.mjs --install` makes git use .githooks, in every worktree of the clone.
import { execFileSync, spawnSync } from 'node:child_process';
import path from 'node:path';
import { getGitleaks } from './gitleaks.mjs';

const config = path.join(import.meta.dirname, '../.gitleaks.toml');
const foundCode = 77; // Not 1, which gitleaks also uses for its own errors.

const git = (...args) => execFileSync('git', args, { encoding: 'utf8' }).trim();

async function check() {
  // Shared by all worktrees and never committed.
  const cache = path.join(path.resolve(git('rev-parse', '--git-common-dir')), 'chat-core-tools');
  const program = await getGitleaks(cache);
  const { status, stdout, stderr, error } = spawnSync(
    program,
    [
      ...['git', '--pre-commit', '--staged', '--redact', '--no-banner', '--config', config],
      ...['--exit-code', String(foundCode), '--report-format', 'json', '--report-path', '-', '.'],
    ],
    { cwd: git('rev-parse', '--show-toplevel'), encoding: 'utf8', maxBuffer: 2 ** 26 },
  );
  if (error) throw error;
  if (status === 0) return;
  if (status !== foundCode) throw new Error(stderr.trim() || `gitleaks ended with ${status}`);
  // Only these fields: even a redacted line could show another secret next to the one that was found.
  const places = JSON.parse(stdout).map(
    (leak) => `  ${leak.File}:${leak.StartLine} (${leak.RuleID})`,
  );
  stop(
    `Commit stopped: this looks like a secret.\n${[...new Set(places)].join('\n')}\n` +
      'Take it out. If it is a real one and has left this computer, revoke it. Make up test values at run time; a public ' +
      'sample needs an entry in .gitleaks.toml.',
  );
}

/** Nobody has to remember it: the SessionStart hook of .claude/settings.json does this. Hooks of the user stay. */
function install() {
  const { stdout } = spawnSync('git', ['config', '--get', 'core.hooksPath'], { encoding: 'utf8' });
  const current = stdout.trim();
  if (current === '') git('config', '--local', 'core.hooksPath', '.githooks');
  else if (current !== '.githooks')
    console.log(
      `No secret scan before a commit: core.hooksPath is ${current}. Call .githooks/pre-commit from there.`,
    );
}

function stop(message) {
  console.error(message);
  process.exitCode = 1;
}

try {
  if (process.argv.includes('--install')) install();
  else await check();
} catch (error) {
  // Not let through: a secret that was pushed counts as leaked, and a warning is easy to miss.
  stop(`Commit stopped: the secret scan could not run, so nothing was checked.\n${error.message}`);
}
