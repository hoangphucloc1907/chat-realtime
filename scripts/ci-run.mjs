// Runs one command in CI and, when it fails, repeats the reason as an annotation, which is readable without signing in.
// Usage: node scripts/ci-run.mjs <command> [arguments…]
import { spawn } from 'node:child_process';

const [command, ...args] = process.argv.slice(2);
let output = '';
const child = spawn(command, args, { stdio: ['inherit', 'pipe', 'pipe'] });
for (const [source, target] of [
  [child.stdout, process.stdout],
  [child.stderr, process.stderr],
]) {
  source.setEncoding('utf8');
  source.on('data', (chunk) => {
    output += chunk;
    target.write(chunk);
  });
}
child.on('error', (error) => finish(1, String(error)));
child.on('close', (code) => finish(code ?? 1, output));

function finish(code, text) {
  process.exitCode = code;
  if (code === 0) return;
  const lines = text
    .replace(/\u001b\[[\d;]*m/g, '')
    .split(/\r?\n/)
    .filter((line) => line.trim());
  const reasons = lines.filter((line) => /\b(error|failed|not allowed|leaks?)\b|✖/i.test(line));
  const message = [...new Set([...reasons.slice(0, 20), '…', ...lines.slice(-10)])].join('\n');
  const escaped = message.slice(0, 6000).replaceAll('%', '%25').replaceAll('\n', '%0A');
  console.log(`\n::error title=${[command, ...args].join(' ').replace(/[,:%]/g, ' ')}::${escaped}`);
}
