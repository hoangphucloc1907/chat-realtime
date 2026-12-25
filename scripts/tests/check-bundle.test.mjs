// Proves that an initial JS bundle above the budget is blocked. Run: node --test "scripts/tests/*.test.mjs"
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { test } from 'node:test';

const script = path.resolve(import.meta.dirname, '../check-bundle.mjs');
const entry = '<script type="module" crossorigin src="/assets/a.js"></script>';
const preload = '<link rel="modulepreload" crossorigin href="/assets/b.js">';

// Random bytes do not compress, so the size on disk is the compressed size.
function check(html, sizes) {
  const dist = mkdtempSync(path.join(tmpdir(), 'bundle-'));
  mkdirSync(path.join(dist, 'assets'));
  writeFileSync(path.join(dist, 'index.html'), html);
  for (const [name, size] of Object.entries(sizes)) {
    writeFileSync(path.join(dist, 'assets', name), randomBytes(size));
  }
  const { status, stdout, stderr } = spawnSync(process.execPath, [script, dist], {
    encoding: 'utf8',
  });
  rmSync(dist, { recursive: true });
  return { status, output: stdout + stderr };
}

test('within the budget; chunks loaded later do not count', () => {
  const { status, output } = check(entry, { 'a.js': 200_000, 'later.js': 200_000 });
  assert.equal(status, 0, output);
});
test('an entry above the budget is blocked', () => {
  assert.match(check(entry, { 'a.js': 260_000 }).output, /over the budget/);
});
test('preloaded chunks count', () => {
  const { status, output } = check(entry + preload, { 'a.js': 130_000, 'b.js': 130_000 });
  assert.equal(status, 1);
  assert.match(output, /over the budget/);
});
test('a page without a script is an error, not a pass', () => {
  assert.match(check('<p></p>', {}).output, /no initial script/);
});
