// Writes the TypeScript types of the web client from docs/03-design/contracts: web/src/api/generated/contract.ts.
// Usage: node scripts/generate-api-types.mjs [--check] [repo root]. --check only compares, for CI.
//
// Written here because every generator that was examined installs argparse, whose licence (Python-2.0 or PSF-2.0) is not
// in the table of the oss-research skill. `paths` has the same structure as that of openapi-typescript, which could
// replace this file. It knows only the keywords that the contracts use and stops at any other.
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { readFromDisk } from './check-contract-changes.mjs';
import { bundleForClient } from './contracts.mjs';

const target = 'web/src/api/generated/contract.ts';
const methods = ['get', 'put', 'post', 'delete', 'patch'];
const primitives = {
  string: 'string',
  integer: 'number',
  number: 'number',
  boolean: 'boolean',
  null: 'null',
};
// Keywords that limit values in a way TypeScript cannot express, or that only describe them.
const ignored = new Set([
  ...[
    'title',
    'description',
    'examples',
    'default',
    'format',
    'pattern',
    'uniqueItems',
    'deprecated',
  ],
  ...['minimum', 'maximum', 'minLength', 'maxLength', 'minItems', 'maxItems'],
]);

/** @returns {string} the TypeScript type of a JSON Schema */
export function typeOf(schema) {
  const { $ref, type, const: value, enum: values, oneOf, anyOf, allOf, items, ...rest } = schema;
  const { properties, required, additionalProperties, maxProperties, ...others } = rest;
  const unknown = Object.keys(others).filter((keyword) => !ignored.has(keyword));
  if (unknown.length > 0) throw new Error(`Keyword not supported: ${unknown.join(', ')}`);

  const parts = [];
  if ($ref) parts.push(`Schemas[${JSON.stringify($ref.split('/').at(-1))}]`);
  if ('const' in schema) parts.push(JSON.stringify(value));
  else if (values) parts.push(union(values.map((item) => JSON.stringify(item))));
  else if (type) parts.push(union([type].flat().map((name) => typeOfName(name, schema))));
  else if (properties || required) parts.push(objectOf(schema));
  for (const choice of [oneOf, anyOf]) if (choice) parts.push(union(choice.map(typeOf)));
  if (allOf) parts.push(...allOf.map(typeOf), ...requiredElsewhere(allOf));
  if (parts.length === 0) return 'unknown';
  return parts.length === 1 ? parts[0] : parts.map(group).join(' & ');
}

function typeOfName(name, schema) {
  if (name === 'object') return objectOf(schema);
  if (name === 'array') return `${group(typeOf(schema.items ?? {}))}[]`;
  return primitives[name];
}

function objectOf({ properties = {}, required = [], additionalProperties, maxProperties }) {
  const names = Object.keys(properties);
  if (names.length === 0) {
    if (maxProperties === 0) return 'Record<string, never>';
    // `object` and not a Record of unknown: a frame joins it with its data, where every misspelled name would then exist.
    return typeof additionalProperties === 'object'
      ? `Record<string, ${typeOf(additionalProperties)}>`
      : 'object';
  }
  return fields(
    names.map((name) => {
      const schema = properties[name] ?? {};
      return field(name, typeOf(schema), required.includes(name), schema.description);
    }),
  );
}

/** A part of an allOf may require a field that another part describes: a frame requires `ts` of the envelope. */
function requiredElsewhere(parts) {
  const names = parts.flatMap(({ properties = {}, required = [] }) =>
    required.filter((name) => !Object.hasOwn(properties, name)),
  );
  if (names.length === 0) return [];
  const others = parts.filter(({ $ref }) => $ref).map(typeOf);
  return [
    `Required<Pick<${others.join(' & ')}, ${names.map((n) => JSON.stringify(n)).join(' | ')}>>`,
  ];
}

const union = (types) => [...new Set(types)].join(' | ');
const group = (type) => (/ [|&] /.test(type) ? `(${type})` : type);
const fields = (lines) => `{\n${lines.join('\n')}\n}`;
const field = (name, type, isRequired, description) =>
  `${comment(description)}${JSON.stringify(name)}${isRequired ? '' : '?'}: ${type};`;
const comment = (text) => (text ? `/** ${text.trim().replaceAll('*/', '* /')} */\n` : '');

/** @returns {string} the whole file */
export function generate(contracts) {
  const { paths, components } = bundleForClient(contracts);
  const resolve = (item) =>
    item.$ref
      ? resolve(components[item.$ref.split('/').at(-2)][item.$ref.split('/').at(-1)])
      : item;
  const media = ({ content }) =>
    fields(Object.entries(content).map(([name, { schema }]) => field(name, typeOf(schema), true)));

  const operation = (shared, { parameters = [], requestBody, responses }) => {
    const all = [...shared, ...parameters].map(resolve);
    const locations = ['query', 'header', 'path', 'cookie'].map((location) => {
      const own = all.filter((parameter) => parameter.in === location);
      const lines = own.map(({ name, schema, required, description }) =>
        field(name, typeOf(schema), required === true, description),
      );
      const isRequired = own.some(({ required }) => required);
      return field(location, own.length > 0 ? fields(lines) : 'never', isRequired);
    });
    const answers = Object.entries(responses).map(([status, response]) => {
      const { content, description } = resolve(response);
      const body = content
        ? field('content', media({ content }), true)
        : field('content', 'never', false);
      return `${comment(description)}${status}: ${fields([body])};`;
    });
    return fields([
      field('parameters', fields(locations), true),
      requestBody
        ? field(
            'requestBody',
            fields([field('content', media(requestBody), true)]),
            requestBody.required === true,
          )
        : field('requestBody', 'never', false),
      field('responses', fields(answers), true),
    ]);
  };

  const routes = Object.entries(paths).map(([route, { parameters = [], ...item }]) => {
    const operations = Object.entries(item).map(([method, definition]) => {
      if (!methods.includes(method)) throw new Error(`${route}: ${method} is not supported`);
      return field(method, operation(parameters, definition), true, definition.summary);
    });
    return field(route, fields(operations), true);
  });
  const schemas = Object.entries(components.schemas).map(([name, schema]) =>
    field(name, typeOf(schema), true, schema.description),
  );
  return indent(
    [
      '// Generated from docs/03-design/contracts by scripts/generate-api-types.mjs. Do not edit.',
      `/** A type of the contract by its name, e.g. Schema<'Message'>. */\nexport type Schema<Name extends keyof Schemas> = Schemas[Name];`,
      `export interface paths ${fields(routes)}`,
      `export interface Schemas ${fields(schemas)}`,
    ].join('\n\n'),
  );
}

function indent(text) {
  let depth = 0;
  const lines = text.split('\n').map((line) => {
    if (line.startsWith('}')) depth--;
    const result = line && '  '.repeat(depth) + line;
    if (line.endsWith('{')) depth++;
    return result;
  });
  return `${lines.join('\n')}\n`;
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  const args = process.argv.slice(2);
  const root = path.resolve(
    args.find((arg) => arg !== '--check') ?? path.join(import.meta.dirname, '..'),
  );
  const file = path.join(root, target);
  const text = generate(readFromDisk(root));
  if (!args.includes('--check')) {
    mkdirSync(path.dirname(file), { recursive: true });
    writeFileSync(file, text);
    console.log(`Written: ${target}`);
  } else if (readFileSync(file, 'utf8') === text) {
    console.log(`Types OK: ${target} matches the contracts.`);
  } else {
    console.error(
      `error: ${target} does not match the contracts; run: node scripts/generate-api-types.mjs`,
    );
    process.exitCode = 1;
  }
}
