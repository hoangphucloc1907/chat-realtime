// Proves that migrations breaking the rules of data-model §7 are blocked. Run: node --test "scripts/tests/*.test.mjs"
import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { test } from 'node:test';

const script = path.resolve(import.meta.dirname, '../check-migrations.mjs');
const timeouts = "SET lock_timeout = '2s';\nSET statement_timeout = '30s';\n";

function check(files) {
  const folder = mkdtempSync(path.join(tmpdir(), 'migrations-'));
  for (const [name, sql] of Object.entries(files)) writeFileSync(path.join(folder, name), sql);
  return new Promise((resolve) => {
    execFile(process.execPath, [script, folder], (error, stdout, stderr) => {
      rmSync(folder, { recursive: true });
      resolve({ code: error?.code ?? 0, output: stdout + stderr });
    });
  });
}

const blocked = {
  'no lock_timeout': [
    { '0001_a.sql': "SET statement_timeout = '30s';\nALTER TABLE a.t ADD COLUMN x bigint;" },
    'require-lock-timeout',
  ],
  'no statement_timeout': [
    { '0001_a.sql': "SET lock_timeout = '2s';\nALTER TABLE a.t ADD COLUMN x bigint;" },
    'require-statement-timeout',
  ],
  'index without CONCURRENTLY': [
    { '0001_a.sql': `${timeouts}CREATE INDEX i ON a.t (x);` },
    'require-concurrent-index-creation',
  ],
  'CONCURRENTLY inside a transaction': [
    { '0001_a.sql': `${timeouts}CREATE INDEX CONCURRENTLY i ON a.t (x);` },
    'ban-concurrent-index-creation-in-transaction',
  ],
  'constraint without NOT VALID': [
    { '0001_a.sql': `${timeouts}ALTER TABLE a.t ADD CONSTRAINT c CHECK (x > 0);` },
    'constraint-missing-not-valid',
  ],
  'changed column type': [
    { '0001_a.sql': `${timeouts}ALTER TABLE a.t ALTER COLUMN x TYPE bigint;` },
    'changing-column-type',
  ],
  'renamed column': [
    { '0001_a.sql': `${timeouts}ALTER TABLE a.t RENAME COLUMN x TO y;` },
    'renaming-column',
  ],
  'volatile default': [
    { '0001_a.sql': `${timeouts}ALTER TABLE a.t ADD COLUMN x uuid DEFAULT gen_random_uuid();` },
    'adding-field-with-default',
  ],
  'dropped column without a reason': [
    { '0001_a.sql': `${timeouts}ALTER TABLE a.t DROP COLUMN x;` },
    'ban-drop-column',
  ],
  'script outside a transaction that cannot be repeated': [
    { '0001_a.notx.sql': `${timeouts}CREATE INDEX CONCURRENTLY i ON a.t (x);` },
    'prefer-robust-stmts',
  ],
  'syntax error': [{ '0001_a.sql': `${timeouts}CREATE TABEL a.t ();` }, 'syntax-error'],
  'own transaction': [{ '0001_a.sql': `${timeouts}BEGIN;\nCOMMIT;` }, 'transaction'],
  'wrong name': [{ 'add_table.sql': timeouts }, 'NNNN_name.sql'],
  'number used twice': [{ '0001_a.sql': timeouts, '0001_b.sql': timeouts }, 'number 0001'],
  'number skipped': [{ '0001_a.sql': timeouts, '0003_b.sql': timeouts }, 'expected 0002'],
};

for (const [name, [files, expected]] of Object.entries(blocked)) {
  test(`blocked: ${name}`, { concurrency: true }, async () => {
    const { code, output } = await check(files);
    assert.equal(code, 1, output);
    assert.ok(output.includes(expected), output);
  });
}

test('allowed: new table with its index, concurrent index, NOT VALID constraint', async () => {
  const { code, output } = await check({
    '0001_a.sql': `${timeouts}CREATE TABLE a.t (id uuid PRIMARY KEY, x bigint);\nCREATE INDEX i ON a.t (x);`,
    '0002_b.notx.sql': `${timeouts}CREATE INDEX CONCURRENTLY IF NOT EXISTS j ON a.t (x);`,
    '0003_c.sql': `${timeouts}ALTER TABLE a.t ADD CONSTRAINT c CHECK (x > 0) NOT VALID;`,
  });
  assert.equal(code, 0, output);
});

test('allowed: the migrations of this repo', async () => {
  const { code, output } = await new Promise((resolve) => {
    execFile(process.execPath, [script], (error, stdout, stderr) =>
      resolve({ code: error?.code ?? 0, output: stdout + stderr }),
    );
  });
  assert.equal(code, 0, output);
});
