// Checks migrations against the rules of data-model §7: file names and numbers here, the SQL with Squawk.
// Usage: node scripts/check-migrations.mjs [folder]. Needs `npm --prefix web ci`.
// An intended exception goes on the line above the statement: -- squawk-ignore <rule>, followed by the reason.
import { spawnSync } from 'node:child_process';
import { readdirSync } from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';

const root = path.resolve(import.meta.dirname, '..');
const folder = path.resolve(process.argv[2] ?? path.join(root, 'migrations'));
const config = path.join(root, 'migrations/.squawk.toml');
const files = readdirSync(folder)
  .filter((file) => file.endsWith('.sql'))
  .sort();
const errors = [];

let expected = 1;
for (const file of files) {
  const number = /^(\d{4})_[a-z0-9_]+(\.notx)?\.sql$/.exec(file)?.[1];
  if (!number) {
    errors.push(`${file}: the name must be NNNN_name.sql or NNNN_name.notx.sql`);
  } else if (Number(number) < expected) {
    errors.push(`${file}: the number ${number} is used twice`);
  } else {
    if (Number(number) > expected) {
      errors.push(`${file}: expected ${String(expected).padStart(4, '0')}`);
    }
    expected = Number(number) + 1;
  }
}

const isOutsideTransaction = (file) => file.endsWith('.notx.sql');
const robust = 'prefer-robust-stmts'; // IF NOT EXISTS: only a script that can stop halfway needs it.
const bigint = 'prefer-bigint-over-int'; // An exclusion here replaces the list in .squawk.toml.
lint(
  files.filter((file) => !isOutsideTransaction(file)),
  ['--assume-in-transaction', `--exclude=${robust},${bigint}`],
);
lint(files.filter(isOutsideTransaction), ['--no-assume-in-transaction']);

if (errors.length > 0) {
  console.error(errors.join('\n'));
  process.exitCode = 1;
} else {
  console.log(`Migrations OK: ${files.length}.`);
}

function lint(names, options) {
  if (names.length === 0) return;
  const require = createRequire(path.join(root, 'web/package.json'));
  const command = require.resolve('squawk-cli/package.json');
  const { stdout, stderr, status, error } = spawnSync(
    process.execPath,
    [path.join(path.dirname(command), 'js/bin/squawk'), '--config', config, ...options, ...names],
    { cwd: folder, encoding: 'utf8' },
  );
  if (error) throw error;
  if (status !== 0) errors.push((stdout + stderr).trim());
}
