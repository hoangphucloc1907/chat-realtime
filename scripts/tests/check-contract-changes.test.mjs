// Proves that a breaking contract change is blocked and an addition is not (ADR-0016). Run: node --test "scripts/tests/*.test.mjs"
import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { cpSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { describe, test } from 'node:test';
import { findBreakingChanges, findProblems, readFromDisk } from '../check-contract-changes.mjs';
import { contractsPath } from '../contracts.mjs';
import { getOasdiff } from '../oasdiff.mjs';
import { verify } from '../release-tool.mjs';

const root = path.resolve(import.meta.dirname, '../..');
const script = path.join(root, 'scripts/check-contract-changes.mjs');
const base = readFromDisk(root);
const string = { type: 'string' };

// Shortcuts to the parts that the cases change.
const schema = (file, name) => (contracts) => contracts.schemas[`${file}.schema.json`].$defs[name];
const component = (name) => (contracts) => contracts.openapi.components.schemas[name];
const entry = (name) => (contracts) => contracts.asyncapi.components.schemas[name];
const endpoint = (route, method) => (contracts) => contracts.openapi.paths[route][method];
const channel = ({ asyncapi }) => asyncapi.channels.realtime;
const message = schema('message', 'Message');
const draft = schema('message', 'MessageDraft');
const inbox = endpoint('/v1/sync/inbox', 'get');

function addRequired(object) {
  object.properties.added = string;
  object.required.push('added');
}
function makeOptional(object, name) {
  object.required = object.required.filter((required) => required !== name);
}
function removeField(object, name) {
  makeOptional(object, name);
  delete object.properties[name];
}

const breaking = {
  'REST: endpoint removed': (c) => delete c.openapi.paths['/v1/me/sessions'],
  'REST: method removed': (c) => delete c.openapi.paths['/v1/me'].patch,
  'REST: success status removed': (c) =>
    delete endpoint('/v1/conversations/direct', 'post')(c).responses['200'],
  'REST: media type changed': (c) => {
    const { content } = endpoint('/v1/me', 'get')(c).responses['200'];
    content['text/plain'] = content['application/json'];
    delete content['application/json'];
  },
  'REST: media type renamed to one that is still JSON': (c) => {
    const { content } = endpoint('/v1/me', 'get')(c).responses['200'];
    content['application/vnd.chat+json'] = content['application/json'];
    delete content['application/json'];
  },
  'REST: deprecated without a date': (c) => (endpoint('/v1/me', 'get')(c).deprecated = true),
  'REST: deprecated for less than six months': (c) => deprecate(endpoint('/v1/me', 'get')(c), 170),
  'REST: sign-in now required': (c) => delete endpoint('/v1/auth/login', 'post')(c).security,
  'REST: query parameter removed': (c) => inbox(c).parameters.pop(),
  'REST: query parameter now required': (c) => (inbox(c).parameters[2].required = true),
  'REST: default of a parameter changed': (c) =>
    (inbox(c).parameters[2].schema.default = 'archived'),
  'response: optional field removed': (c) => removeField(message(c), 'fallback'),
  'response: required field removed': (c) => removeField(message(c), 'seq'),
  'response: field no longer always there': (c) => makeOptional(message(c), 'seq'),
  'response: type of a field changed': (c) => (message(c).properties.seq = string),
  'response: type shared by many fields changed': (c) =>
    (schema('common', 'Seq')(c).type = 'string'),
  'response: format changed': (c) => (schema('common', 'Uuid')(c).format = 'uri'),
  'response: fixed value changed': (c) =>
    (component('TokenResponse')(c).properties.token_type.const = 'Other'),
  'response: field now nullable': (c) =>
    (component('Me')(c).properties.display_name.type = ['string', 'null']),
  'response: field now nullable, written with oneOf': (c) => {
    const { properties } = message(c);
    properties.created_at = { oneOf: [properties.created_at, { type: 'null' }] };
  },
  'response: field removed inside oneOf': (c) =>
    delete message(c).properties.reply_to.oneOf[0].properties.preview,
  'response: field removed inside an array': (c) =>
    removeField(schema('message', 'ReactionSummary')(c), 'me'),
  'request: field removed': (c) => delete draft(c).properties.reply_to_seq,
  'request: required field added': (c) => addRequired(draft(c)),
  'request: field now required': (c) => draft(c).required.push('metadata'),
  'request: limit lowered': (c) =>
    (schema('message', 'TextBlock')(c).properties.text.maxLength = 100),
  'request: field now read-only': (c) => (draft(c).properties.metadata.readOnly = true),
  'request: enum value removed': (c) => draft(c).properties.type.enum.pop(),
  'request: pattern changed': (c) =>
    (endpoint('/v1/me/username', 'put')(c).requestBody.content[
      'application/json'
    ].schema.properties.username.pattern = '^[a-z]+$'),
  'request: kind of block removed': (c) => draft(c).properties.content.items.anyOf.pop(),
  'request: field removed inside anyOf': (c) =>
    delete schema('message', 'TextBlock')(c).properties.mentions,
  'frame: removed': (c) => {
    delete channel(c).messages.notice;
    const { sendEvents } = c.asyncapi.operations;
    sendEvents.messages = sendEvents.messages.filter(({ $ref }) => !$ref.endsWith('/notice'));
  },
  'frame: renamed': (c) => (entry('PongFrame')(c).allOf[1].properties.type.const = 'pong2'),
  'frame: name that the server accepts changed': (c) =>
    (entry('PingFrame')(c).allOf[1].properties.type.const = 'ping2'),
  'frame: field of the server removed': (c) =>
    delete schema('ws-frames', 'HelloOkData')(c).properties.min_client_version,
  'frame: data no longer always there': (c) => (entry('PongFrame')(c).allOf[1].required = ['ts']),
  'frame: required field for the client added': (c) =>
    addRequired(schema('ws-frames', 'MarkReadData')(c)),
  'frame: limit for the client lowered': (c) =>
    (schema('ws-frames', 'AckDeliveredData')(c).properties.items.maxItems = 10),
  'frame: version of the envelope changed': (c) =>
    (schema('ws-frames', 'Envelope')(c).properties.v.const = 2),
  'handshake: subprotocol changed': (c) =>
    (channel(c).bindings.ws.headers.properties['Sec-WebSocket-Protocol'].const = 'chatcore.v2'),
  'handshake: address changed': (c) => (channel(c).address = '/rt/v2'),
  'handshake: required parameter added': (c) => addRequired(channel(c).bindings.ws.query),
  'stream: field removed': (c) => delete entry('GatewayDelivery')(c).properties.traceparent,
  'stream: required field added': (c) => addRequired(entry('ReceiptCommand')(c)),
  'event: removed': ({ schemas }) => delete schemas['events.schema.json'].$defs.UserLockedV1,
  'event: optional field removed': (c) =>
    delete schema('events', 'UserLockedV1')(c).properties.report_id,
  'event: required field added': (c) => addRequired(schema('events', 'UserLockedV1')(c)),
  'event: type of a field changed': (c) =>
    (schema('events', 'MessageCreatedV1')(c).properties.content = { type: 'object' }),
  'event: envelope field removed': (c) =>
    delete schema('events', 'CloudEvent')(c).properties.traceparent,
};

const additions = {
  nothing: () => {},
  'REST: endpoint': ({ openapi }) =>
    (openapi.paths['/v1/added'] = structuredClone(openapi.paths['/v1/me/sessions'])),
  'REST: major version 2 beside version 1': (c) => {
    const get = structuredClone(endpoint('/v1/me', 'get')(c));
    get.responses['200'].content['application/json'].schema = { type: 'object' };
    c.openapi.paths['/v2/me'] = { get };
  },
  'REST: error status': (c) =>
    (endpoint('/v1/me', 'get')(c).responses['401'] = {
      $ref: '#/components/responses/Unauthorized',
    }),
  'REST: deprecated for more than six months': (c) => deprecate(endpoint('/v1/me', 'get')(c), 190),
  'response: optional field': (c) => (message(c).properties.added = string),
  'response: required field': (c) => addRequired(message(c)),
  'response: enum value': (c) => schema('common', 'PrincipalKind')(c).enum.push('added'),
  'response: kind of content block': (c) =>
    schema(
      'message',
      'ContentBlock',
    )(c).anyOf.unshift({
      type: 'object',
      required: ['type', 'url'],
      properties: { type: { const: 'link' }, url: string },
    }),
  'request: optional field': (c) => (draft(c).properties.added = string),
  'frame: new one': (c) => {
    const { channels, components, operations } = c.asyncapi;
    channels.realtime.messages.added = { $ref: '#/components/messages/added' };
    components.messages.added = {
      name: 'added',
      payload: { $ref: '#/components/schemas/PongFrame' },
    };
    operations.sendEvents.messages.push({ $ref: '#/channels/realtime/messages/added' });
  },
  'frame: optional field in both directions': (c) => {
    schema('ws-frames', 'PongData')(c).properties.added = string;
    schema('ws-frames', 'HelloData')(c).properties.added = string;
  },
  'stream: optional field': (c) => (entry('GatewayDelivery')(c).properties.added = string),
  'event: optional field': (c) => (schema('events', 'UserLockedV1')(c).properties.added = string),
  'event: enum value': (c) =>
    schema('events', 'MemberRemovedV1')(c).properties.reason.enum.push('added'),
  'event: version 2 beside version 1': ({ schemas }) => {
    const { $defs } = schemas['events.schema.json'];
    $defs.UserLockedV2 = structuredClone($defs.UserLockedV1);
    addRequired($defs.UserLockedV2);
  },
};

// What the base already deprecates, the days until its sunset, and whether it may be removed now. Two days, because the
// dates here are those of UTC and oasdiff takes the local one, which can be a day earlier or later.
const sessions = endpoint('/v1/me/sessions', 'get');
const removeSessions = ({ openapi }) => delete openapi.paths['/v1/me/sessions'];
const removals = [
  ['endpoint before its sunset', 2, false, sessions, removeSessions],
  ['endpoint after its sunset', -2, true, sessions, removeSessions],
  [
    'field after its sunset',
    ...[-2, false, (c) => message(c).properties.fallback],
    (c) => delete message(c).properties.fallback,
  ],
  [
    'field of a request after its sunset',
    ...[-2, false, (c) => draft(c).properties.metadata],
    (c) => delete draft(c).properties.metadata,
  ],
  [
    'parameter after its sunset',
    ...[-2, false, (c) => inbox(c).parameters[2]],
    (c) => inbox(c).parameters.pop(),
  ],
];
function deprecate(item, days) {
  item.deprecated = true;
  const sunset = new Date(Date.now() + days * 24 * 60 * 60 * 1000);
  item['x-sunset'] = sunset.toISOString().slice(0, 10);
}

function changed(change) {
  const contracts = structuredClone(base);
  change(contracts);
  return contracts;
}

await getOasdiff(); // Once, before the cases run at the same time.
describe('contract changes', { concurrency: 6 }, () => {
  for (const [name, change] of Object.entries(breaking)) {
    test(`blocked: ${name}`, async () => {
      assert.notDeepEqual(await findBreakingChanges(base, changed(change)), []);
    });
  }
  for (const [name, days, isAllowed, find, remove] of removals) {
    test(`${isAllowed ? 'allowed' : 'blocked'}: removed a deprecated ${name}`, async () => {
      const deprecated = changed((contracts) => deprecate(find(contracts), days));
      const revision = structuredClone(deprecated);
      remove(revision);
      assert.equal((await findBreakingChanges(deprecated, revision)).length === 0, isAllowed);
    });
  }
  for (const [name, change] of Object.entries(additions)) {
    test(`allowed: ${name}`, async () => {
      assert.deepEqual(await findBreakingChanges(base, changed(change)), []);
    });
  }
});

describe('accepted breaking changes (ADR-0029)', async () => {
  const removeField = (c) => delete message(c).properties.fallback;
  const lines = await findBreakingChanges(base, changed(removeField));
  const accept = (change) => ({
    change,
    story: 'STORY-0006',
    reason: 'Nobody uses it yet',
    approved: 'EM/PO, 2026-12-25',
  });
  const all = lines.map(accept);
  const problems = (before, after, change = removeField) =>
    findProblems(
      { ...base, exceptions: before },
      { ...changed(change), exceptions: [...before, ...after] },
    );

  test('allowed: every reported line has a new exception', async () => {
    assert.ok(lines.length > 1);
    assert.deepEqual(await problems([], all), []);
  });
  test('blocked: one line has no exception', async () => {
    assert.deepEqual(await problems([], all.slice(1)), [lines[0]]);
  });
  test('blocked: the exception was already in the target branch', async () => {
    assert.deepEqual(await problems(all, []), lines);
  });
  test('allowed: the same change again, with an exception of its own', async () => {
    const again = all.map((exception) => ({ ...exception, story: 'STORY-0401' }));
    assert.deepEqual(await problems(all, again), []);
  });
  test('allowed: old exceptions are history and need no change', async () => {
    assert.deepEqual(await problems(all, [], () => {}), []);
  });
  test('blocked: a new exception matches no change', async () => {
    const [problem, ...others] = await problems([], [...all, accept('POST /v1/other: removed')]);
    assert.match(problem, /matches no change.*POST \/v1\/other/);
    assert.deepEqual(others, []);
  });
  test('blocked: an exception is there twice', async () => {
    assert.match((await problems([], [...all, all[0]])).join(), /twice/);
  });
  test('blocked: no wildcards, only the exact line', async () => {
    const wildcards = ['*', '.*', lines[0].slice(0, 20), `${lines[0]} `].map(accept);
    assert.equal((await problems([], wildcards)).length, lines.length + wildcards.length);
  });
  for (const field of ['change', 'story', 'reason', 'approved']) {
    test(`blocked: an exception without ${field}`, async () => {
      const incomplete = [{ ...all[0], [field]: '' }, ...all.slice(1)];
      assert.match((await problems([], incomplete)).join(), new RegExp(`needs .*${field}`));
    });
  }
});

test('the command compares the files with a commit and fails only for a breaking change', () => {
  const folder = mkdtempSync(path.join(tmpdir(), 'contracts-repo-'));
  try {
    const git = (...args) => execFileSync('git', args, { cwd: folder, stdio: 'pipe' });
    const run = (commit) => {
      const result = spawnSync(process.execPath, [script, commit, folder], { encoding: 'utf8' });
      return { code: result.status, output: result.stdout + result.stderr };
    };
    const file = path.join(folder, contractsPath, 'schemas/message.schema.json');
    const edit = (from, to) => {
      const text = readFileSync(file, 'utf8');
      assert.ok(text.includes(from));
      writeFileSync(file, text.replace(from, to));
    };
    cpSync(path.join(root, contractsPath), path.join(folder, contractsPath), { recursive: true });
    git('init', '--quiet', '--initial-branch', 'main');
    git('add', '.');
    git('-c', 'user.name=t', '-c', 'user.email=t@example.com', 'commit', '--quiet', '-m', 'base');

    edit('"metadata": { "type": "object" },', '"metadata": { "type": "object" }, "x": {},');
    assert.equal(run('HEAD').code, 0);

    edit('"fallback": { "type": ["string", "null"], "maxLength": 1000 },', '');
    const { code, output } = run('HEAD');
    assert.equal(code, 1, output);
    assert.match(output, /fallback/);

    const change = /^error: (.*)$/gm;
    const exceptions = [...output.matchAll(change)].map(([, line]) => ({
      ...{ change: line, story: 'STORY-0006', reason: 'Test', approved: 'EM/PO, 2026-12-25' },
    }));
    const list = path.join(folder, contractsPath, 'accepted-breaking-changes.json');
    writeFileSync(list, JSON.stringify(exceptions));
    assert.equal(run('HEAD').code, 0, 'accepted');
    writeFileSync(list, '[]');

    assert.notEqual(run('no-such-commit').code, 0);

    // Without a base it is the commit where the branch left `dev`, also in a clone that has only `origin/dev`.
    git('checkout', '--quiet', '-b', 'feat/x');
    git('update-ref', 'refs/remotes/origin/dev', 'HEAD');
    assert.equal(run('').code, 1);
    git('update-ref', '-d', 'refs/remotes/origin/dev');
    assert.match(run('').output, /neither origin\/dev nor dev/);
    git('branch', 'dev');
    assert.equal(run('').code, 1);
  } finally {
    rmSync(folder, { recursive: true });
  }
});

test('a download with another content is refused', () => {
  const hash = 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad';
  assert.equal(verify('abc', hash), 'abc');
  assert.throws(() => verify('abd', hash), /SHA-256/);
});
