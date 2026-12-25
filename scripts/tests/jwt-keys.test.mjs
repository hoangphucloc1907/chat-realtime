import assert from 'node:assert/strict';
import { createPrivateKey, createPublicKey, sign, verify } from 'node:crypto';
import test from 'node:test';
import { addKey, promoteKey, pruneKeys } from '../jwt-keys.mjs';

const operations = ({ keys }) => keys.map((key) => key.key_ops.join());

test('the first key signs', () => {
  assert.deepEqual(operations(addKey({ keys: [] })), ['sign,verify']);
});

test('a rotation always has exactly one signing key and keeps the old one until the end', () => {
  const first = addKey({ keys: [] });
  const added = addKey(first);
  const promoted = promoteKey(added);
  const pruned = pruneKeys(promoted);

  assert.deepEqual(operations(added), ['sign,verify', 'verify']);
  assert.deepEqual(operations(promoted), ['verify', 'sign,verify']);
  assert.deepEqual(promoted.keys.map((key) => key.kid), added.keys.map((key) => key.kid));
  assert.deepEqual(pruned.keys.map((key) => key.kid), [added.keys[1].kid]);
  assert.notEqual(added.keys[0].kid, added.keys[1].kid);
});

test('steps in the wrong order are refused', () => {
  const first = addKey({ keys: [] });
  assert.throws(() => promoteKey(first), /run "add"/);
  assert.throws(() => pruneKeys(addKey(first)), /run "promote"/);
  assert.throws(() => promoteKey(promoteKey(addKey(first))), /run "add"/);
});

test('a key signs what its public part verifies', () => {
  const [{ d, ...key }] = addKey({ keys: [] }).keys;
  const signature = sign('sha256', Buffer.from('x'), createPrivateKey({ key: { ...key, d }, format: 'jwk' }));
  assert.ok(verify('sha256', Buffer.from('x'), createPublicKey({ key, format: 'jwk' }), signature));
});
