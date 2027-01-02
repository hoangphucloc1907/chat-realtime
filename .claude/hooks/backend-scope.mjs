// Chooses the backend tests for the files that changed. A guess to save time: CI runs every test on every pull request.
// What is not listed here is not known, and then every test runs.
import { readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';

const integration = 'tests/ChatCore.IntegrationTests';
/** The more files use a helper, the less a selection saves. */
const maxFiles = 15;
const messaging = 'src/Modules/Messaging/ChatCore.Messaging';

/** For every change of a module: security, the contract, and the small projects. */
const common = {
  files: /^(SEC|ContractTests)/,
  projects: ['ChatCore.ArchitectureTests', 'ChatCore.Host.Tests'],
};

/**
 * The first rule that fits a file counts. `files` are the test files it needs; `all` is the reason to run every test.
 * Not here on purpose: Identity, Realtime and the rest of Messaging, which are security and the message core.
 */
export const rules = [
  { paths: /^src\/.*\.(csproj|json|md)$/, all: 'project file' },
  { paths: /^src\/Modules\/\w+\/ChatCore\.\w+\.Contracts\//, all: 'contract between modules' },
  { paths: /^src\/Modules\/Notification\//, files: /^(AT_FR080_|AT_FR081_|BR020_PushRulesTests)/, common },
  { paths: /^src\/Modules\/Analytics\//, files: /^KPI01_/, common },
  {
    paths: /^src\/(Modules\/Media|ChatCore\.ImageProcessor)\//,
    files: /^(AT_FR006_|AT_FR043_|AT_FR044_|FR043_|StateConvergenceTests)/,
    common,
  },
  {
    paths: /^src\/Modules\/Presence\//,
    files: /^(AT_FR062_|AT_FR063_|BR020_|Presence\w+Tests|VisibilityCacheTests)/,
    common,
  },
  {
    paths: new RegExp(
      `^${messaging}/.*/(UpdateSettingsHandler|IConversationSettingsStore|PostgreSqlConversationSettingsStore)\\.cs$`,
    ),
    files: /^(AT_FR027_|AT_FR028_|StateConvergenceTests)/,
    common,
  },
  {
    paths: new RegExp(`^${messaging}/Application/ListMembersHandler\\.cs$`),
    files: /^(AT_FR024_|AT_FR025_)/,
    common,
  },
  {
    paths: new RegExp(`^${messaging}/Application/Read(Message)?ReceiptsHandler\\.cs$`),
    files: /^(AT_FR060_|AT_FR061_)/,
    common,
  },
  { paths: /^docs\/03-design\/contracts\//, files: /^(ContractTests|SEC_QS012_)/ },
  { paths: /^tests\/StateConvergence\//, files: /^StateConvergenceTests/ },
  { paths: /^tests\/Load\// }, // k6 and Node, no .NET test.
];

const isTest = (source) => /\[(Fact|Theory)\b/.test(source);
const declaration =
  /^(?:(?:public|internal|file|sealed|static|abstract|partial|readonly) )*(?:class|record struct|record class|record|interface|struct|enum) (\w+)/gm;
const extension = /\bstatic .*?(\w+)(?:<[^>()]*>)?\(\s*this /g;
const find = (source, pattern) => [...source.matchAll(pattern)].map((match) => match[1]);

/** The files of the integration tests without the lines that are comments, which name other tests. */
function readSources(root) {
  const folder = path.join(root, integration);
  return new Map(
    readdirSync(folder)
      .filter((name) => name.endsWith('.cs'))
      .map((name) => [
        name,
        readFileSync(path.join(folder, name), 'utf8').replace(/^\s*\/\/.*$/gm, ''),
      ]),
  );
}

/** The file and every file that uses it, also through others: by its types and its extension methods. */
function findUsers(sources, name) {
  const users = new Set([name]);
  for (const user of users) {
    const source = sources.get(user);
    const names = [...find(source, declaration), ...find(source, extension)];
    if (names.length === 0) continue;
    const pattern = new RegExp(`\\b(${names.join('|')})\\b`);
    for (const [other, text] of sources) if (pattern.test(text)) users.add(other);
  }
  return [...users].filter((user) => isTest(sources.get(user)));
}

/**
 * @param {string} root
 * @param {string[]} changed paths from the root, with /
 * @returns {{ all: string } | { classes: string[], projects: string[] }} `all`: the reason to run every test
 */
export function findScope(root, changed) {
  const sources = readSources(root);
  const files = new Set();
  const projects = new Set();
  const add = (pattern) => {
    for (const [name, source] of sources) if (pattern.test(name) && isTest(source)) files.add(name);
  };

  for (const file of changed) {
    const rule = rules.find(({ paths }) => paths.test(file));
    if (rule?.all) return { all: `${file}: ${rule.all}` };
    if (rule) {
      if (rule.files) add(rule.files);
      if (rule.common) {
        add(rule.common.files);
        for (const project of rule.common.projects) projects.add(project);
      }
      continue;
    }

    const [, project, name] = /^tests\/(ChatCore\.\w+(?:\.\w+)?)\/(.+\.cs)$/.exec(file) ?? [];
    if (!project) return { all: `${file}: not in the table of backend-scope.mjs` };
    if (`tests/${project}` !== integration) {
      projects.add(project);
      continue;
    }
    const source = sources.get(name);
    if (!source) return { all: `${file}: deleted or moved` };
    if (/\[assembly:|\bglobal using\b|ModuleInitializer/.test(source))
      return { all: `${file}: counts for all tests` };
    const users = findUsers(sources, name);
    if (users.length === 0) return { all: `${file}: no test uses it` };
    if (users.length > maxFiles) return { all: `${file}: ${users.length} test files use it` };
    for (const user of users) files.add(user);
  }

  const classes = [...files].flatMap((name) =>
    find(sources.get(name), /^(?:(?:public|internal|sealed|partial) )*class (\w+)/gm),
  );
  return { classes: [...new Set(classes)].sort(), projects: [...projects].sort() };
}

/** Every test: those of the accounts cannot run beside others in one process, so they get their own. As in ci.yml. */
const every = [
  `dotnet test --project ${integration} --no-build --filter-trait Process=accounts`,
  'dotnet test --solution ChatCore.slnx --no-build --filter-not-trait Process=accounts',
];

/** @returns {(string | string[])[]} one after the other; those in a list run at the same time */
export function findCommands(scope) {
  const build = 'dotnet build ChatCore.slnx --nologo -v quiet';
  const format = 'dotnet format ChatCore.slnx --verify-no-changes';
  if (scope.all) return [build, format, every];
  const filters = scope.classes.map((name) => `--filter-class ChatCore.IntegrationTests.${name}`);
  const tests = [
    ...(filters.length > 0
      ? [`dotnet test --project ${integration} --no-build ${filters.join(' ')}`]
      : []),
    ...scope.projects.map((project) => `dotnet test --project tests/${project} --no-build`),
  ];
  return tests.length === 0 ? [] : [build, [format, ...tests]];
}

export function describe(scope) {
  if (scope.all) return `every test, because of ${scope.all}`;
  const names = [...scope.projects, ...scope.classes];
  return names.length === 0
    ? 'no backend test for these files'
    : `only ${names.join(', ')}; CI runs the rest`;
}
