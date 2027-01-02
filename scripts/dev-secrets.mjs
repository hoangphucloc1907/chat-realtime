// Generates the fake secrets of the local profile in .secrets/ (ignored by git; environments-and-config §4).
// Existing files are kept, because a new value would no longer match the data volumes.
import { createECDH, randomBytes } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { addKey } from './jwt-keys.mjs';

const folder = path.resolve(import.meta.dirname, '../.secrets');
const password = () => randomBytes(24).toString('base64url');
const hex = (bytes) => randomBytes(bytes).toString('hex');

/** The public key belongs to the private one, which is there already: it comes first in the list below. */
function vapidPublicKey() {
  const pair = createECDH('prime256v1');
  pair.setPrivateKey(readFileSync(path.join(folder, 'vapid_private_key'), 'utf8').trim(), 'base64url');
  return pair.getPublicKey('base64url');
}

function vapidPrivateKey() {
  const pair = createECDH('prime256v1');
  pair.generateKeys();
  // Always 32 bytes: without this a key that begins with a zero would be shorter.
  return Buffer.from(pair.getPrivateKey('hex').padStart(64, '0'), 'hex').toString('base64url');
}

const secrets = {
  postgres_password: password,
  db_app_password: password,
  db_migrator_password: password,
  redis_password: password,
  cursor_hmac_key: () => hex(32),
  jwt_signing_keys: () => JSON.stringify(addKey({ keys: [] })),
  vapid_private_key: vapidPrivateKey,
  vapid_public_key: vapidPublicKey,
  objectstore_rpc_secret: () => hex(32),
  objectstore_admin_token: password,
  // The format Garage requires for a key: "GK" + 12 bytes in hex, and a secret of 32 bytes in hex.
  // One pair for each role that uses the storage (ADR-0021 §3).
  objectstore_api_access_key: () => `GK${hex(12)}`,
  objectstore_api_secret_key: () => hex(32),
  objectstore_worker_access_key: () => `GK${hex(12)}`,
  objectstore_worker_secret_key: () => hex(32),
};

// The folder is private; the files are readable by everyone because containers run as different users.
mkdirSync(folder, { recursive: true, mode: 0o700 });
for (const [name, generate] of Object.entries(secrets)) {
  const file = path.join(folder, name);
  if (existsSync(file)) {
    console.log(`kept     ${name}`);
  } else {
    writeFileSync(file, generate(), { mode: 0o644 });
    console.log(`created  ${name}`);
  }
}
