// Proves that the rules of coding-guidelines §8.2 are still reported: the samples violate them on purpose, and a missing
// report is an error, so that an upgrade cannot silently drop a rule.
// A line names its expected reports in a comment: `expect: <rule>, <rule>`, or `expect-next:` on the line above.
// Usage: node scripts/check-rule-samples.mjs. Needs `npm --prefix web ci`.
import { spawn } from 'node:child_process';
import { globSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';

const root = path.resolve(import.meta.dirname, '..');
const backend = path.join(root, 'scripts/rule-samples');
const web = path.join(root, 'web/rule-samples');
const generated = path.join(backend, 'obj/audit');
const webTool = (name) => path.join(root, 'web/node_modules', name);
const errors = [];
let count = 0;

await Promise.all([dotnet(), eslint(), typescript(), prettier(), nugetAudit(), npmAudit()]);
if (errors.length > 0) {
  console.error(errors.sort().join('\n'));
  process.exitCode = 1;
} else {
  console.log(`Rule samples OK: ${count} violations reported.`);
}

async function dotnet() {
  const { output } = await run(
    'dotnet',
    ['build', 'RuleSamples.csproj', '--no-incremental', '--nologo'],
    backend,
  );
  const reported = [...output.matchAll(/([\w.]+\.cs)\((\d+),\d+\): error (\w+):/g)];
  compare(
    'dotnet build',
    expected(backend, '*.cs'),
    reported.map(([, file, line, rule]) => `${file}:${line} ${rule}`),
    output,
  );
}

async function eslint() {
  const args = [
    webTool('eslint/bin/eslint.js'),
    '--config',
    '../eslint.config.js',
    '-f',
    'json',
    '.',
  ];
  const { output, stdout } = await run(process.execPath, args, web);
  const reported = parseJson(stdout, []).flatMap(({ filePath, messages }) =>
    messages
      .filter(({ severity }) => severity === 2)
      .map(({ line, ruleId }) => `${relative(filePath)}:${line} ${ruleId ?? 'unused-directive'}`),
  );
  const rules = expected(web, 'src/**/*.{ts,tsx}').filter((rule) => !/ TS\d+$/.test(rule));
  compare('eslint', rules, reported, output);
}

async function typescript() {
  const { output } = await run(
    process.execPath,
    [webTool('typescript/bin/tsc'), '-b', '--force'],
    web,
  );
  const reported = [...output.matchAll(/^(\S+)\((\d+),\d+\): error (TS\d+):/gm)];
  const rules = expected(web, 'src/**/*.{ts,tsx}').filter((rule) => / TS\d+$/.test(rule));
  compare(
    'tsc',
    rules,
    reported.map(([, file, line, rule]) => `${file}:${line} ${rule}`),
    output,
  );
}

async function prettier() {
  const args = [webTool('prettier/bin/prettier.cjs'), '--check', '--stdin-filepath', 'src/a.ts'];
  const { code } = await run(process.execPath, args, path.dirname(web), 'const a = "b"\n');
  must('prettier: wrong quotes', code !== 0);
}

// The vulnerable packages are written at run time, restored but never run, so that scanners do not report this repo.
async function nugetAudit() {
  mkdirSync(path.join(generated, 'nuget'), { recursive: true });
  writeFileSync(
    path.join(generated, 'nuget/Audit.csproj'),
    `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
    <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
    <RestoreLockedMode>false</RestoreLockedMode>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Remove="@(PackageReference)" />
    <PackageReference Include="Newtonsoft.Json" Version="12.0.1" />
  </ItemGroup>
</Project>
`,
  );
  const { code, output } = await run(
    'dotnet',
    ['restore', 'Audit.csproj'],
    path.join(generated, 'nuget'),
  );
  must('NuGet audit: High vulnerability', code !== 0 && /error NU1903/.test(output), output);
}

async function npmAudit() {
  const folder = path.join(generated, 'npm');
  mkdirSync(folder, { recursive: true });
  const dependencies = { lodash: '4.17.15' };
  const about = { name: 'audit', version: '1.0.0' };
  const packages = {
    '': { ...about, dependencies },
    'node_modules/lodash': { version: '4.17.15' },
  };
  writeFileSync(path.join(folder, 'package.json'), JSON.stringify({ ...about, dependencies }));
  writeFileSync(
    path.join(folder, 'package-lock.json'),
    JSON.stringify({ ...about, lockfileVersion: 3, requires: true, packages }),
  );
  const args = ['audit', '--package-lock-only', '--audit-level=high', '--json'];
  const { code, stdout, output } = await run('npm', args, folder);
  const high = parseJson(stdout, {}).metadata?.vulnerabilities?.high ?? 0;
  must('npm audit: High vulnerability', code !== 0 && high > 0, output);
}

function expected(folder, pattern) {
  return globSync(pattern, { cwd: folder }).flatMap((file) =>
    readFileSync(path.join(folder, file), 'utf8')
      .split('\n')
      .flatMap((text, index) => {
        const [, next, rules] = /\/\/ expect(-next)?: (.+?)\s*$/.exec(text) ?? [];
        const line = index + (next ? 2 : 1);
        return (
          rules?.split(', ').map((rule) => `${file.replaceAll('\\', '/')}:${line} ${rule}`) ?? []
        );
      }),
  );
}

function compare(tool, wanted, reports, output) {
  const reported = new Set(reports);
  count += wanted.length;
  if (wanted.length === 0) errors.push(`${tool}: no samples found`);
  if (reported.size === 0) errors.push(`${tool}: reported nothing\n${output.slice(-2000)}`);
  for (const rule of wanted) if (!reported.has(rule)) errors.push(`${tool}: not reported: ${rule}`);
}

function must(name, reported, output = '') {
  count++;
  if (!reported) errors.push(`not reported: ${name}\n${output.slice(-2000)}`);
}

function relative(file) {
  return path.relative(web, file).replaceAll('\\', '/');
}

function parseJson(text, fallback) {
  try {
    return JSON.parse(text);
  } catch {
    return fallback;
  }
}

function run(command, args, cwd, input = '') {
  return new Promise((resolve, reject) => {
    // npm is a .cmd file on Windows, which only a shell can start; the arguments are constants.
    const shell = command === 'npm' && process.platform === 'win32';
    const child = spawn(command, args, { cwd, shell });
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', (chunk) => (stdout += chunk));
    child.stderr.on('data', (chunk) => (stderr += chunk));
    child.on('error', reject);
    child.on('close', (code) => resolve({ code, stdout, output: stdout + stderr }));
    child.stdin.end(input);
  });
}
