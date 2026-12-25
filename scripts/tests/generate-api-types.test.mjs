// Proves what the type generator writes and that a stale file is reported. Run: node --test "scripts/tests/*.test.mjs"
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import {
  appendFileSync,
  cpSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { contractsPath } from '../contracts.mjs';
import { typeOf } from '../generate-api-types.mjs';

const root = path.resolve(import.meta.dirname, '../..');
const script = path.join(root, 'scripts/generate-api-types.mjs');

const types = [
  [{}, 'unknown'],
  [{ type: 'string', format: 'uuid', maxLength: 5 }, 'string'],
  [{ type: 'integer' }, 'number'],
  [{ type: ['string', 'null'] }, 'string | null'],
  [{ const: 'text' }, '"text"'],
  [{ type: ['string', 'null'], enum: ['a', null] }, '"a" | null'],
  [{ $ref: '#/components/schemas/Uuid', description: 'x' }, 'Schemas["Uuid"]'],
  [{ oneOf: [{ $ref: '#/components/schemas/Uuid' }, { type: 'null' }] }, 'Schemas["Uuid"] | null'],
  [{ type: 'array', items: { type: ['string', 'null'] } }, '(string | null)[]'],
  [{ type: 'object' }, 'object'],
  [{ type: 'object', maxProperties: 0 }, 'Record<string, never>'],
  [{ type: 'object', additionalProperties: { type: 'string' } }, 'Record<string, string>'],
  [
    { type: 'object', required: ['a'], properties: { a: { type: 'string' }, 'b-c': {} } },
    '{ "a": string; "b-c"?: unknown; }',
  ],
  [
    { allOf: [{ $ref: '#/components/schemas/Envelope' }, { properties: { a: {} } }] },
    'Schemas["Envelope"] & { "a"?: unknown; }',
  ],
  // A frame requires a field that the envelope describes.
  [
    { allOf: [{ $ref: '#/x/Envelope' }, { properties: { a: {} }, required: ['a', 'ts'] }] },
    'Schemas["Envelope"] & { "a": unknown; } & Required<Pick<Schemas["Envelope"], "ts">>',
  ],
];
for (const [schema, expected] of types) {
  test(`type of ${JSON.stringify(schema)}`, () => {
    assert.equal(typeOf(schema).replace(/\s+/g, ' '), expected);
  });
}

test('a keyword that the generator does not know is an error, not a wrong type', () => {
  assert.throws(() => typeOf({ type: 'object', patternProperties: {} }), /patternProperties/);
});

test('--check fails when the contract or the generated file has changed, until it is generated again', () => {
  const folder = mkdtempSync(path.join(tmpdir(), 'types-'));
  try {
    const run = (...args) => spawnSync(process.execPath, [script, ...args, folder]).status;
    const generated = path.join(folder, 'web/src/api/generated/contract.ts');
    mkdirSync(path.dirname(generated), { recursive: true });
    cpSync(path.join(root, contractsPath), path.join(folder, contractsPath), { recursive: true });
    cpSync(path.join(root, 'web/src/api/generated/contract.ts'), generated);
    assert.equal(run('--check'), 0, 'the file in the repo is up to date');

    const schema = path.join(folder, contractsPath, 'schemas/message.schema.json');
    const text = readFileSync(schema, 'utf8');
    writeFileSync(schema, text.replace('"seq": {', '"added": { "type": "string" }, "seq": {'));
    assert.equal(run('--check'), 1, 'the contract has changed');
    assert.equal(run(), 0);
    assert.match(readFileSync(generated, 'utf8'), /"added"\?: string/);
    assert.equal(run('--check'), 0);

    appendFileSync(generated, '// edited by hand\n');
    assert.equal(run('--check'), 1, 'the file has changed');
  } finally {
    rmSync(folder, { recursive: true });
  }
});
