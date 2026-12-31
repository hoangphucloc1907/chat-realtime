// Blocks NuGet and npm packages whose declared licence is not in the table of .claude/skills/oss-research/SKILL.md (RISK-014).
// Usage: node scripts/check-licences.mjs [repo root]. Needs `dotnet restore ChatCore.slnx`; npm licences are in package-lock.json.
import { existsSync, globSync, readFileSync } from 'node:fs';
import { homedir } from 'node:os';
import path from 'node:path';

const root = path.resolve(process.argv[2] ?? path.join(import.meta.dirname, '..'));
const cache = process.env.NUGET_PACKAGES ?? path.join(homedir(), '.nuget/packages');
const readJson = (file) => JSON.parse(readFileSync(path.join(root, file), 'utf8'));

const allowed = new Set([
  'MIT',
  'Apache-2.0',
  'BSD-2-Clause',
  'BSD-3-Clause',
  'ISC',
  'PostgreSQL',
  'MPL-2.0',
]);
// Exceptions accepted by the EM/PO on 2026-12-25; the reasons are in the skill. A new one needs the EM/PO.
const npmDevelopmentOnly = {
  minimatch: 'BlueOak-1.0.0',
  '@isaacs/nonrecursive-glob-match': 'BlueOak-1.0.0',
  'caniuse-lite': 'CC-BY-4.0',
  'language-subtag-registry': 'CC0-1.0',
};
// Font files only (OQ-032): the scopes of Fontsource contain nothing else.
const isFont = (name, licence) => licence === 'OFL-1.1' && /^@fontsource(-variable)?\//.test(name);
// Table "Licensing" of the skill: LGPL only for an unmodified native library that is loaded at run time. libvips is
// decided by ADR-0012; its packages contain nothing else, and only the image processor may refer to them.
const nugetNative = /^NetVips\.Native\.(linux|win)-x64$/;
const nugetTestsOnly = { CycleDetection: '2.0.0' };

const errors = [];
let count = 0;

for (const [location, entry] of Object.entries(readJson('web/package-lock.json').packages)) {
  if (location === '' || entry.link) continue;
  count++;
  const name = entry.name ?? location.split('node_modules/').at(-1);
  const exception =
    entry.dev === true &&
    Object.hasOwn(npmDevelopmentOnly, name) &&
    npmDevelopmentOnly[name] === entry.license;
  if (!exception && !isFont(name, entry.license) && !isAllowed(entry.license)) {
    report(
      'npm',
      `${name}@${entry.version}`,
      entry.license,
      entry.dev ? 'development' : 'run time',
    );
  }
}

const nuget = new Map(); // "name@version" -> lock files that contain it
for (const file of globSync('{src,tests,scripts}/**/packages.lock.json', { cwd: root })) {
  for (const packages of Object.values(readJson(file).dependencies)) {
    for (const [name, { resolved, type }] of Object.entries(packages)) {
      if (type === 'Project') continue;
      const id = `${name}@${resolved}`;
      nuget.set(id, [...(nuget.get(id) ?? []), file.replaceAll('\\', '/')]);
    }
  }
}
for (const [id, files] of nuget) {
  count++;
  const [name, version] = id.split('@');
  const folder = path.join(cache, name.toLowerCase(), version.toLowerCase());
  const nuspec = path.join(folder, `${name.toLowerCase()}.nuspec`);
  if (!existsSync(nuspec)) {
    errors.push(`NuGet ${id}: not in ${cache}; run dotnet restore first`);
    continue;
  }
  const licence = /<license\s+type="expression"[^>]*>([^<]+)</.exec(
    readFileSync(nuspec, 'utf8'),
  )?.[1];
  const pinned = nugetTestsOnly[name];
  if (pinned && (version !== pinned || files.some((file) => !file.startsWith('tests/')))) {
    errors.push(`NuGet ${id}: the exception covers only ${pinned} in tests/ (used by ${files})`);
  } else if (nugetNative.test(name) && licence?.trim() === 'LGPL-3.0-or-later') {
    continue;
  } else if (!isAllowed(licence?.trim())) {
    report('NuGet', id, licence, files.join(', '));
  }
}

if (errors.length > 0) {
  console.error(errors.join('\n'));
  process.exitCode = 1;
} else {
  console.log(`Licences OK: ${count} packages.`);
}

function report(source, id, licence, where) {
  errors.push(`${source} ${id}: licence "${licence ?? 'not declared'}" is not allowed (${where})`);
}

// SPDX expressions: one side of OR is enough, AND needs both. Anything unknown is refused.
function isAllowed(expression) {
  if (typeof expression !== 'string') return false;
  const tokens = expression.match(/[()]|[^\s()]+/g) ?? [];
  const either = () => {
    let result = both();
    while (tokens[0] === 'OR') {
      tokens.shift();
      result = both() || result;
    }
    return result;
  };
  const both = () => {
    let result = single();
    while (tokens[0] === 'AND') {
      tokens.shift();
      result = single() && result;
    }
    return result;
  };
  const single = () => {
    const token = tokens.shift();
    if (token !== '(') return allowed.has(token);
    const result = either();
    return tokens.shift() === ')' && result;
  };
  return either() && tokens.length === 0;
}
