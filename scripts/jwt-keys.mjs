// Changes the secret jwt_signing_keys, a private JWK Set, without signing anybody out (runbook RB-11). Deploy after every
// step: an api reads its keys when it starts.
// Usage: node scripts/jwt-keys.mjs add <file>      adds a key that only verifies (in an empty set it also signs)
//        node scripts/jwt-keys.mjs promote <file>  lets the newest key sign, and the others only verify
//        node scripts/jwt-keys.mjs prune <file>    removes the keys that only verify
// It prints key IDs, never keys.
import { generateKeyPairSync } from 'node:crypto';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';

const signs = (key) => key.key_ops.includes('sign');
const operations = (canSign) => (canSign ? ['sign', 'verify'] : ['verify']);

export function addKey({ keys }) {
  const { privateKey } = generateKeyPairSync('ec', { namedCurve: 'P-256' });
  const { x, y, d } = privateKey.export({ format: 'jwk' });
  // Unique within the set, and shows the operator which key is older.
  const kid = `${new Date().toISOString().replace(/\W/g, '')}-${x.slice(0, 6)}`;
  const key = { kty: 'EC', crv: 'P-256', kid, use: 'sig', alg: 'ES256', key_ops: operations(keys.length === 0), x, y, d };
  return { keys: [...keys, key] };
}

export function promoteKey({ keys }) {
  if (keys.length < 2 || signs(keys.at(-1))) throw new Error('There is no new key; run "add" and deploy first.');
  return { keys: keys.map((key, index) => ({ ...key, key_ops: operations(index === keys.length - 1) })) };
}

export function pruneKeys({ keys }) {
  // After "add" the key that does not sign yet is the new one.
  if (!signs(keys.at(-1))) throw new Error('The newest key does not sign yet; run "promote" and deploy first.');
  return { keys: keys.filter(signs) };
}

if (process.argv[1] && path.resolve(process.argv[1]) === import.meta.filename) {
  const change = { add: addKey, promote: promoteKey, prune: pruneKeys }[process.argv[2]];
  const file = process.argv[3];
  if (!change || !file) {
    console.error('Usage: node scripts/jwt-keys.mjs add|promote|prune <file>');
    process.exit(2);
  }
  const set = change(existsSync(file) ? JSON.parse(readFileSync(file, 'utf8')) : { keys: [] });
  // In place, so an existing file keeps its owner and its mode, which decide whether the container can read it.
  writeFileSync(file, JSON.stringify(set), { mode: 0o600 });
  for (const key of set.keys) console.log(`${key.kid}  ${key.key_ops.join(', ')}`);
}
