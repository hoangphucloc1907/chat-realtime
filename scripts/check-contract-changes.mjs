// Blocks changes of docs/03-design/contracts that break clients or consumers of the same major version (ADR-0016): REST,
// WebSocket frames, internal streams and domain events. A new major version is a new path, channel or event (`/v2/…`,
// `chatcore.v2`, `…V2`) beside the old one, which the comparison sees as an addition.
// Until the public demo, the EM/PO can accept single breaking changes in accepted-breaking-changes.json (ADR-0029).
// Usage: node scripts/check-contract-changes.mjs [base commit] [repo root]. Compares the files on disk with the base,
// which is by default the commit where this branch left `dev`. Needs `npm --prefix web ci`.
//
// scripts/contract-severity.txt changes what oasdiff reports where ADR-0016 decides differently:
// - err: a field, parameter or header may not disappear even if it was optional or deprecated ("fields are not
//   removed"), and a default may not change ("meanings do not change");
// - info: clients tolerate unknown enum values and content blocks, so new ones are additions.
// What oasdiff only warns about (it cannot tell whether a new pattern accepts the old values, for example) is blocked too.
// An endpoint may be removed when it was deprecated with a date (`x-sunset`) at least six months ahead that has passed.
import { execFile, execFileSync, spawnSync } from 'node:child_process';
import { mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { promisify } from 'node:util';
import { bundleForComparison, contractsPath, exceptionsFile, readContracts } from './contracts.mjs';
import { getOasdiff } from './oasdiff.mjs';

const severity = path.join(import.meta.dirname, 'contract-severity.txt');
const warning = 2; // The levels of oasdiff: 1 info, 2 warning, 3 error.
const sixMonths = 184; // days (NFR-055)

/** @returns {Promise<string[]>} one line per breaking change */
export async function findBreakingChanges(base, revision) {
  const program = await getOasdiff();
  const folder = mkdtempSync(path.join(tmpdir(), 'contracts-'));
  try {
    writeFileSync(path.join(folder, 'base.json'), JSON.stringify(bundleForComparison(base)));
    writeFileSync(
      path.join(folder, 'revision.json'),
      JSON.stringify(bundleForComparison(revision)),
    );
    // Without --fail-on the exit code only says whether the comparison worked; execFile throws when it did not.
    const { stdout } = await promisify(execFile)(
      program,
      [
        ...['breaking', 'base.json', 'revision.json'],
        ...['--format', 'json', '--flatten-allof', '--severity-levels', severity],
        ...['--deprecation-days-stable', String(sixMonths)],
      ],
      { cwd: folder, maxBuffer: 64 * 1024 * 1024 },
    );
    const changes = JSON.parse(stdout).filter(({ level }) => level >= warning);
    return [
      ...new Set(
        changes.map(({ operation, path: place, id, text }) =>
          `${operation} ${place}: ${text} [${id}]`.replaceAll('`', "'"),
        ),
      ),
    ];
  } finally {
    rmSync(folder, { recursive: true });
  }
}

/**
 * The breaking changes that nobody accepted, and the exceptions that are wrong. Only exceptions that the base does not
 * have count: an old one stays in the file as history and must not let the same change through again (ADR-0029).
 */
export async function findProblems(base, revision) {
  const changes = await findBreakingChanges(base, revision);
  const fields = ['change', 'story', 'reason', 'approved'];
  const keyOf = (exception) => JSON.stringify(fields.map((field) => exception[field]));
  const old = new Set(base.exceptions.map(keyOf));
  const added = revision.exceptions.filter((exception) => !old.has(keyOf(exception)));
  const accepted = new Set();
  const problems = [];
  for (const exception of added) {
    const { change } = exception;
    const missing = fields.filter((field) => !exception[field]?.trim());
    let problem;
    if (missing.length > 0) problem = `needs ${missing.join(', ')}`;
    else if (accepted.has(change)) problem = 'is there twice';
    else if (!changes.includes(change)) problem = 'matches no change';
    if (problem) problems.push(`${exceptionsFile}: an exception ${problem}: ${change}`);
    else accepted.add(change);
  }
  return [...problems, ...changes.filter((change) => !accepted.has(change))];
}

export function readFromDisk(root) {
  const folder = path.join(root, contractsPath);
  const files = readdirSync(folder, { recursive: true }).map((file) => file.replaceAll('\\', '/'));
  return readContracts(files, (file) => readFileSync(path.join(folder, file), 'utf8'));
}

function readFromGit(root, commit) {
  const git = (...args) => execFileSync('git', args, { cwd: root, encoding: 'utf8' });
  const files = git('ls-tree', '-r', '-z', '--name-only', commit, `${contractsPath}/`)
    .split('\0')
    .filter(Boolean)
    .map((file) => file.slice(contractsPath.length + 1));
  return readContracts(files, (file) => git('show', `${commit}:${contractsPath}/${file}`));
}

function findBranchPoint(root) {
  for (const branch of ['origin/dev', 'dev']) {
    const { status, stdout } = spawnSync('git', ['merge-base', 'HEAD', branch], {
      cwd: root,
      encoding: 'utf8',
    });
    if (status === 0) return stdout.trim();
  }
  throw new Error('There is neither origin/dev nor dev to compare with; name a base commit');
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  const root = path.resolve(process.argv[3] ?? path.join(import.meta.dirname, '..'));
  const base = process.argv[2] || findBranchPoint(root);
  const problems = await findProblems(readFromGit(root, base), readFromDisk(root));
  if (problems.length > 0) {
    console.error(`Breaking contract changes since ${base} (ADR-0016, ADR-0029):`);
    console.error(problems.map((problem) => `error: ${problem}`).join('\n'));
    process.exitCode = 1;
  } else {
    console.log(`Contracts OK: no breaking change that was not accepted since ${base}.`);
  }
}
