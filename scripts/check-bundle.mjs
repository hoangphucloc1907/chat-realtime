// Blocks a production build whose initial JS is above 250 KB compressed (NFR-007, CG-60).
// Usage: node scripts/check-bundle.mjs [dist folder], after `npm --prefix web run build`.
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { gzipSync } from 'node:zlib';

const budget = 250_000;
const dist = path.resolve(process.argv[2] ?? path.join(import.meta.dirname, '../web/dist'));
const html = readFileSync(path.join(dist, 'index.html'), 'utf8');

// Vite lists the entry as a script and its static imports as modulepreload links; other chunks load later.
const files = [...html.matchAll(/<(?:script|link)\b[^>]*?\b(?:src|href)="\/?([^"]+\.js)"/g)];
let total = 0;
for (const [, file] of files) total += gzipSync(readFileSync(path.join(dist, file))).length;

const summary = `${total} bytes of ${budget} compressed in ${files.length} file(s)`;
if (files.length === 0) {
  console.error('Bundle: no initial script found in index.html');
  process.exitCode = 1;
} else if (total > budget) {
  console.error(`Bundle: over the budget: ${summary}`);
  process.exitCode = 1;
} else {
  console.log(`Bundle OK: ${summary}.`);
}
