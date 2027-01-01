// Proves that packages outside the licence table are blocked. Run: node --test "scripts/tests/*.test.mjs"
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { test } from 'node:test';

const script = path.resolve(import.meta.dirname, '../check-licences.mjs');

function write(file, content) {
  mkdirSync(path.dirname(file), { recursive: true });
  writeFileSync(file, content);
}

// npm: { name: lock entry }. nuget: [{ name, version, metadata, project }]; no metadata means that the package was not restored.
function check({ npm = {}, nuget = [] }) {
  const root = mkdtempSync(path.join(tmpdir(), 'licences-'));
  const cache = path.join(root, 'cache');
  const packages = { '': { name: 'web' } };
  for (const [name, entry] of Object.entries(npm)) {
    packages[`node_modules/${name}`] = { version: '1.0.0', ...entry };
  }
  write(path.join(root, 'web/package-lock.json'), JSON.stringify({ packages }));
  for (const { name, version = '1.0.0', metadata, project = 'src/App' } of nuget) {
    const dependencies = { 'net10.0': { [name]: { type: 'Transitive', resolved: version } } };
    write(path.join(root, project, 'packages.lock.json'), JSON.stringify({ dependencies }));
    const id = name.toLowerCase();
    if (metadata !== undefined) {
      write(
        path.join(cache, id, version, `${id}.nuspec`),
        `<package><metadata>${metadata}</metadata></package>`,
      );
    }
  }
  const { status, stdout, stderr } = spawnSync(process.execPath, [script, root], {
    encoding: 'utf8',
    env: { ...process.env, NUGET_PACKAGES: cache },
  });
  rmSync(root, { recursive: true });
  return { status, output: stdout + stderr };
}

const mit = '<license type="expression">MIT</license>';
const dev = true;

const allowed = {
  'npm MIT': { npm: { a: { license: 'MIT' } } },
  'npm choice with one allowed licence': { npm: { a: { license: '(MIT OR GPL-3.0-only)' } } },
  'npm combination of allowed licences': { npm: { a: { license: 'MIT AND ISC' } } },
  'BlueOak minimatch in development': {
    npm: { minimatch: { license: 'BlueOak-1.0.0', version: '99.0.0', dev } },
  },
  'nested caniuse-lite in development': {
    npm: { 'a/node_modules/caniuse-lite': { license: 'CC-BY-4.0', dev } },
  },
  'OFL font at run time': { npm: { '@fontsource/some-font': { license: 'OFL-1.1' } } },
  'libvips, a native library (ADR-0012)': {
    nuget: [
      {
        name: 'NetVips.Native.linux-x64',
        metadata: '<license type="expression">LGPL-3.0-or-later</license>',
      },
    ],
  },
  'NuGet MIT': { nuget: [{ name: 'A.B', metadata: mit }] },
  'CycleDetection 2.0.0 in tests': {
    nuget: [{ name: 'CycleDetection', version: '2.0.0', metadata: mit, project: 'tests/T' }],
  },
};
for (const [name, input] of Object.entries(allowed)) {
  test(`allowed: ${name}`, () => {
    const { status, output } = check(input);
    assert.equal(status, 0, output);
  });
}

const blocked = {
  'npm GPL': [{ npm: { a: { license: 'GPL-3.0-only', dev } } }, 'a@1.0.0'],
  'npm combination with a forbidden licence': [
    { npm: { a: { license: '(MIT AND AGPL-3.0-only)' } } },
    'AGPL-3.0-only',
  ],
  'npm without a licence': [{ npm: { a: {} } }, 'a@1.0.0'],
  'npm without a licence in development': [{ npm: { a: { dev } } }, 'a@1.0.0'],
  'npm free text': [{ npm: { a: { license: 'SEE LICENSE IN LICENSE' } } }, 'a@1.0.0'],
  'excepted npm package at run time': [
    { npm: { minimatch: { license: 'BlueOak-1.0.0' } } },
    'minimatch@1.0.0',
  ],
  'excepted npm package that is also an optional run-time dependency': [
    { npm: { minimatch: { license: 'BlueOak-1.0.0', devOptional: true } } },
    'minimatch@1.0.0',
  ],
  'excepted npm package with another licence': [
    { npm: { 'caniuse-lite': { license: 'CC-BY-NC-4.0', dev } } },
    'CC-BY-NC-4.0',
  ],
  'excepted licence on another package': [
    { npm: { a: { license: 'BlueOak-1.0.0', dev } } },
    'a@1.0.0',
  ],
  'OFL on a package that is not a font': [
    { npm: { 'fontsource-tools': { license: 'OFL-1.1' } } },
    'fontsource-tools@1.0.0',
  ],
  'font with another licence': [
    { npm: { '@fontsource/some-font': { license: 'CC-BY-NC-4.0' } } },
    'CC-BY-NC-4.0',
  ],
  'NuGet GPL': [
    { nuget: [{ name: 'A', metadata: '<license type="expression">GPL-2.0-only</license>' }] },
    'GPL-2.0-only',
  ],
  'LGPL on another package': [
    {
      nuget: [
        { name: 'NetVips.Other', metadata: '<license type="expression">LGPL-3.0-or-later</license>' },
      ],
    },
    'LGPL-3.0-or-later',
  ],
  'NuGet licence in a file': [
    { nuget: [{ name: 'A', metadata: '<license type="file">LICENSE</license>' }] },
    'A@1.0.0',
  ],
  'NuGet licence as an address': [
    { nuget: [{ name: 'A', metadata: '<licenseUrl>https://example.com</licenseUrl>' }] },
    'A@1.0.0',
  ],
  'NuGet package that is not restored': [{ nuget: [{ name: 'A' }] }, 'dotnet restore'],
  'another version of CycleDetection': [
    { nuget: [{ name: 'CycleDetection', version: '2.0.1', metadata: mit, project: 'tests/T' }] },
    'CycleDetection@2.0.1',
  ],
  'CycleDetection outside tests': [
    { nuget: [{ name: 'CycleDetection', version: '2.0.0', metadata: mit }] },
    'CycleDetection@2.0.0',
  ],
};
for (const [name, [input, message]] of Object.entries(blocked)) {
  test(`blocked: ${name}`, () => {
    const { status, output } = check(input);
    assert.equal(status, 1, output);
    assert.ok(output.includes(message), output);
  });
}
