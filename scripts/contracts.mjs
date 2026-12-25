// Reads docs/03-design/contracts and joins it into OpenAPI documents without external references, the one format that both
// the comparison (oasdiff) and the type generator understand.
import { createRequire } from 'node:module';
import path from 'node:path';

export const contractsPath = 'docs/03-design/contracts';
export const exceptionsFile = 'accepted-breaking-changes.json';
const { parse } = createRequire(path.join(import.meta.dirname, '../web/package.json'))('yaml');

/**
 * @param {string[]} files relative to the contracts folder
 * @param {(file: string) => string} read
 */
export function readContracts(files, read) {
  const contracts = {
    openapi: parse(read('openapi.yaml')),
    asyncapi: parse(read('asyncapi.yaml')),
    schemas: {},
    exceptions: files.includes(exceptionsFile) ? JSON.parse(read(exceptionsFile)) : [],
  };
  for (const file of files.filter((name) => name.startsWith('schemas/')).sort()) {
    contracts.schemas[path.posix.basename(file)] = JSON.parse(read(file));
  }
  return contracts;
}

/** The REST API as it is, plus the WebSocket frames as the schemas ClientFrame and ServerFrame. */
export function bundleForClient({ openapi, asyncapi, schemas }) {
  const { 'events.schema.json': _, ...shared } = schemas;
  const frames = listMessages(asyncapi).filter(({ address }) => !isInternal(address));
  const names = (direction) => frames.filter((frame) => frame[direction]).map(schemaName);
  const oneOf = (direction) => ({
    oneOf: names(direction).map((name) => ({ $ref: `#/components/schemas/${name}` })),
  });
  const { components, ...document } = withLocalRefs(openapi);
  return {
    ...document,
    components: {
      ...components,
      schemas: joinSchemas(
        components.schemas,
        sharedSchemas(shared),
        withLocalRefs(pick(asyncapi.components.schemas, frames.map(schemaName))),
        { ClientFrame: oneOf('received'), ServerFrame: oneOf('sent') },
      ),
    },
  };
}

/**
 * Everything for the comparison of two versions. A frame, stream entry or event has no diff tool of its own, so each
 * becomes an operation: what we receive is its request and what we send is its response.
 */
export function bundleForComparison({ openapi, asyncapi, schemas }) {
  const paths = {};
  const add = (address, name, schema, isRequest, isResponse) => {
    const content = { 'application/json': { schema } };
    paths[`/${address.replace(/^\//, '').replace(/[{}]/g, '')}/${name}`] = {
      post: {
        operationId: `${address} ${name}`,
        security: [],
        ...(isRequest && { requestBody: { required: true, content } }),
        responses: { 200: { description: name, ...(isResponse && { content }) } },
      },
    };
  };

  for (const { address, name, payload, received, sent } of listMessages(asyncapi)) {
    // The internal streams connect processes of this system. During a deployment an old one reads what a new one
    // writes and the other way round, so both directions count. The same is true for events, which are kept for days.
    const both = isInternal(address);
    add(address, name, withLocalRefs(payload), received || both, sent || both);
  }
  for (const name of Object.keys(schemas['events.schema.json'].$defs)) {
    add('events', name, { $ref: `#/components/schemas/${name}` }, true, true);
  }
  for (const [name, { address, bindings }] of Object.entries(asyncapi.channels)) {
    if (bindings?.ws) paths[address] = handshake(name, bindings.ws);
  }

  const { components, ...document } = withLocalRefs(openapi);
  return withoutDeprecatedFields({
    ...document,
    paths: { ...document.paths, ...paths },
    components: {
      ...components,
      schemas: joinSchemas(
        components.schemas,
        withLocalRefs(asyncapi.components.schemas),
        sharedSchemas(schemas),
      ),
    },
  });
}

/** oasdiff lets a deprecated field or parameter disappear; ADR-0016 has such an end only for endpoints and versions. */
function withoutDeprecatedFields(node) {
  if (Array.isArray(node)) return node.map(withoutDeprecatedFields);
  if (node === null || typeof node !== 'object') return node;
  return Object.fromEntries(
    Object.entries(node)
      .filter(([key, value]) => key !== 'deprecated' || value !== true || 'responses' in node)
      .map(([key, value]) => [key, withoutDeprecatedFields(value)]),
  );
}

const isInternal = (address) => !address.startsWith('/');
const schemaName = ({ payload }) => payload.$ref.split('/').at(-1);
const pick = (object, keys) => Object.fromEntries(keys.map((key) => [key, object[key]]));

function handshake(operationId, { method, query, headers }) {
  const parameters = [
    ['query', query],
    ['header', headers],
  ].flatMap(([location, { properties = {}, required = [] } = {}]) =>
    Object.entries(properties).map(([name, schema]) => ({
      name,
      in: location,
      required: required.includes(name),
      // oasdiff compares the values of a parameter only when they are an enum.
      schema: schema.const === undefined ? withLocalRefs(schema) : { enum: [schema.const] },
    })),
  );
  const responses = { 101: { description: 'Open' } };
  return { [method.toLowerCase()]: { operationId, security: [], parameters, responses } };
}

/** The messages of every channel, with the directions seen from the described application (the gateway). */
function listMessages(asyncapi) {
  const messages = new Map();
  const follow = (item) =>
    item.$ref
      ? follow(
          item.$ref
            .slice(2)
            .split('/')
            .reduce((node, key) => node[key.replaceAll('~1', '/')], asyncapi),
        )
      : item;
  const collect = ({ channel, messages: used }, action) => {
    const { address } = follow(channel);
    for (const reference of used) {
      const key = reference.$ref;
      const { name, payload } = follow(reference);
      messages.set(key, { address, name: key.split('/').at(-1), type: name, payload });
      messages.get(key)[action] = true;
    }
  };
  for (const operation of Object.values(asyncapi.operations)) {
    collect(operation, operation.action === 'receive' ? 'received' : 'sent');
    if (operation.reply) collect(operation.reply, 'sent');
  }
  for (const [name, channel] of Object.entries(asyncapi.channels)) {
    for (const message of Object.keys(channel.messages)) {
      if (!messages.has(`#/channels/${name}/messages/${message}`)) {
        throw new Error(`asyncapi.yaml: no operation uses the message ${name}/${message}`);
      }
    }
  }
  return [...messages.values()];
}

/** Every $defs entry of the JSON Schemas under its own name. */
function sharedSchemas(schemas) {
  return joinSchemas(...Object.values(schemas).map(({ $defs }) => withLocalRefs($defs)));
}

function joinSchemas(...groups) {
  const joined = {};
  for (const [name, schema] of groups.flatMap((group) => Object.entries(group))) {
    if (Object.hasOwn(joined, name)) throw new Error(`Two schemas have the name ${name}`);
    joined[name] = schema;
  }
  return joined;
}

function withLocalRefs(node) {
  if (Array.isArray(node)) return node.map(withLocalRefs);
  if (node === null || typeof node !== 'object') return node;
  return Object.fromEntries(
    Object.entries(node).map(([key, value]) => [
      key,
      key === '$ref' && typeof value === 'string'
        ? value.replace(/^.*#\/\$defs\//, '#/components/schemas/')
        : withLocalRefs(value),
    ]),
  );
}
