// Acceptance check of the object storage (ADR-0024), against the running local profile:
// presigned POST with a size limit, presigned GET, and CORS restricted to the application's origin.
// Presigning follows AWS Signature Version 4, without an SDK, so that the check shows exactly what is sent.
import { createHash, createHmac, randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import path from 'node:path';

const endpoint = 'http://localhost:' + (process.env.CHATCORE_FILES_PORT ?? '9000');
const origin =
  process.env.CHATCORE_APP_URL ?? 'http://localhost:' + (process.env.CHATCORE_HTTP_PORT ?? '18080');
const region = 'garage';
const bucket = 'uploads';
const limit = 1024;

const secrets = path.resolve(
  import.meta.dirname,
  '..',
  process.env.CHATCORE_SECRETS_DIR ?? '.secrets',
);
const secret = (name) => readFileSync(path.join(secrets, name), 'utf8').trim();
const accessKey = secret('objectstore_api_access_key');
const hmac = (key, data) => createHmac('sha256', key).update(data).digest();

function sign(day, text) {
  const start = 'AWS4' + secret('objectstore_api_secret_key');
  const key = [day, region, 's3', 'aws4_request'].reduce(hmac, start);
  return hmac(key, text).toString('hex');
}

function now() {
  const stamp = new Date().toISOString().replace(/[-:]|\.\d{3}/g, '');
  const day = stamp.slice(0, 8);
  return { stamp, day, scope: [day, region, 's3', 'aws4_request'].join('/') };
}

async function post(key, body, tamper = {}) {
  const { stamp, day, scope } = now();
  const fields = {
    key,
    'x-amz-algorithm': 'AWS4-HMAC-SHA256',
    'x-amz-credential': accessKey + '/' + scope,
    'x-amz-date': stamp,
  };
  const conditions = [
    { bucket },
    ...Object.entries(fields).map(([name, value]) => ({ [name]: value })),
    ['content-length-range', 1, limit],
  ];
  const expiration = new Date(Date.now() + 600_000).toISOString();
  const policy = Buffer.from(JSON.stringify({ expiration, conditions })).toString('base64');

  const form = new FormData();
  const all = { ...fields, policy, 'x-amz-signature': sign(day, policy), ...tamper };
  for (const [name, value] of Object.entries(all)) form.append(name, value);
  form.append('file', new Blob([body]));
  return fetch(endpoint + '/' + bucket, { method: 'POST', body: form, headers: { origin } });
}

function presignGet(key) {
  const { stamp, day, scope } = now();
  const query = new URLSearchParams({
    'X-Amz-Algorithm': 'AWS4-HMAC-SHA256',
    'X-Amz-Credential': accessKey + '/' + scope,
    'X-Amz-Date': stamp,
    'X-Amz-Expires': '300',
    'X-Amz-SignedHeaders': 'host',
  }).toString();
  const target = '/' + bucket + '/' + key;
  const host = 'host:' + new URL(endpoint).host;
  const request = ['GET', target, query, host, '', 'host', 'UNSIGNED-PAYLOAD'].join('\n');
  const digest = createHash('sha256').update(request).digest('hex');
  const signature = sign(day, ['AWS4-HMAC-SHA256', stamp, scope, digest].join('\n'));
  return endpoint + target + '?' + query + '&X-Amz-Signature=' + signature;
}

const preflight = (from) =>
  fetch(endpoint + '/' + bucket, {
    method: 'OPTIONS',
    headers: { origin: from, 'access-control-request-method': 'POST' },
  });

let failed = false;
function report(name, passed, detail) {
  if (!passed) failed = true;
  console.log((passed ? 'PASS  ' : 'FAIL  ') + name + ' (' + detail + ')');
}

const key = 'check/' + randomUUID();
const tooLargeKey = 'check/' + randomUUID();
const content = 'x'.repeat(limit);

const accepted = await post(key, content);
report('POST within the limit succeeds', accepted.ok, 'HTTP ' + accepted.status);
const allowed = accepted.headers.get('access-control-allow-origin');
report('POST answer allows the application origin', allowed === origin, 'allow-origin ' + allowed);

const tooLarge = await post(tooLargeKey, content + 'x');
report('POST above the limit is rejected', tooLarge.status >= 400, 'HTTP ' + tooLarge.status);
const missing = await fetch(presignGet(tooLargeKey));
report('Rejected upload stored nothing', missing.status === 404, 'HTTP ' + missing.status);

const otherKey = await post(key, 'x', { key: tooLargeKey });
report('POST to another key is rejected', otherKey.status >= 400, 'HTTP ' + otherKey.status);

const read = await fetch(presignGet(key));
report('Presigned GET returns the object', (await read.text()) === content, 'HTTP ' + read.status);
const unsigned = await fetch(endpoint + '/' + bucket + '/' + key);
report('GET without a signature is rejected', unsigned.status === 403, 'HTTP ' + unsigned.status);

const own = await preflight(origin);
const ownOrigin = own.headers.get('access-control-allow-origin');
report(
  'Preflight allows the application origin',
  own.ok && ownOrigin === origin,
  'HTTP ' + own.status,
);
const foreign = await preflight('https://attacker.example');
// A browser refuses a preflight whose status is not 2xx, whatever its headers are. Garage 2.6 adds "allow-origin: *"
// to every error answer (src/api/s3/error.rs), so the header alone says nothing here.
report('Preflight refuses another origin', !foreign.ok, 'HTTP ' + foreign.status);
const foreignRead = await fetch(presignGet(key), {
  headers: { origin: 'https://attacker.example' },
});
const foreignOrigin = foreignRead.headers.get('access-control-allow-origin');
report(
  'Another origin may not read an object',
  foreignOrigin === null,
  'allow-origin ' + foreignOrigin,
);

process.exitCode = failed ? 1 : 0;
