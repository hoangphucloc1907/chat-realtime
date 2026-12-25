// Proves that a contract with an error does not pass the lint (redocly.yaml). Run: node --test "scripts/tests/*.test.mjs"
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { cpSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { contractsPath } from '../contracts.mjs';

const root = path.resolve(import.meta.dirname, '../..');
const cli = path.join(root, 'web/node_modules/@redocly/cli/bin/cli.js');

const errors = {
  'unknown keyword in OpenAPI': ['openapi.yaml', 'operationId: getMe', 'operationIdd: getMe'],
  'operation ID used twice in OpenAPI': [
    'openapi.yaml',
    'operationId: updateMe',
    'operationId: getMe',
  ],
  'path parameter not described in OpenAPI': ['openapi.yaml', 'name: session_id', 'name: session'],
  'unknown action in AsyncAPI': ['asyncapi.yaml', 'action: receive', 'action: get'],
  'broken reference in AsyncAPI': ['asyncapi.yaml', '#/$defs/PongData', '#/$defs/Pong'],
};
for (const [name, [file, from, to]] of Object.entries(errors)) {
  test(`blocked: ${name}`, () => {
    const folder = mkdtempSync(path.join(tmpdir(), 'lint-'));
    try {
      cpSync(path.join(root, contractsPath), path.join(folder, contractsPath), { recursive: true });
      cpSync(path.join(root, 'redocly.yaml'), path.join(folder, 'redocly.yaml'));
      const target = path.join(folder, contractsPath, file);
      const text = readFileSync(target, 'utf8');
      assert.ok(text.includes(from));
      writeFileSync(target, text.replace(from, to));
      const { status, stderr } = spawnSync(process.execPath, [cli, 'lint'], {
        cwd: folder,
        encoding: 'utf8',
      });
      assert.equal(status, 1, stderr);
    } finally {
      rmSync(folder, { recursive: true });
    }
  });
}
