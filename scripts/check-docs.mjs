// Checks the documentation: internal links, IDs, contract syntax and $ref targets, backlog.md against backlog.csv.
// Usage: node scripts/check-docs.mjs [repo root]
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';

const root = path.resolve(process.argv[2] ?? path.join(import.meta.dirname, '..'));
const errors = [];
const read = (file) => readFileSync(path.join(root, file), 'utf8').replace(/^\uFEFF/, '');

const files = execFileSync('git', ['ls-files', '-co', '--exclude-standard', '-z'], {
  cwd: root,
  encoding: 'utf8',
})
  .split('\0')
  .filter((file) => file && existsSync(path.join(root, file)));
const markdown = files.filter((file) => file.endsWith('.md'));
const contracts = files.filter((file) =>
  /^docs\/03-design\/contracts\/.*\.(ya?ml|json)$/.test(file),
);

const headings = new Map();

// Anchors as GitHub generates them, without the numbering of repeated headings.
function anchors(file) {
  if (!headings.has(file)) {
    const prose = read(file).replace(/^(`{3,})[^\n]*\n[\s\S]*?^\1`*[ \t]*$/gm, '');
    const slugs = [...prose.matchAll(/^#{1,6} +(.+?)\s*$/gm)].map(([, heading]) =>
      heading
        .replace(/\[([^\]]*)\]\([^)]*\)/g, '$1')
        .toLowerCase()
        .replace(/[^\p{L}\p{N}\p{M}_\- ]/gu, '')
        .replaceAll(' ', '-'),
    );
    headings.set(file, new Set(slugs));
  }
  return headings.get(file);
}

function checkFrontMatter() {
  const index = read('docs/README.md');
  for (const file of markdown.filter((name) => name.startsWith('docs/'))) {
    const status = /^---\r?\n[\s\S]*?^status: *(\S+)[\s\S]*?^---/m.exec(read(file))?.[1];
    if (!['draft', 'review', 'approved', 'historical'].includes(status)) {
      errors.push(`${file}:1 missing or unknown status in the front matter`);
    } else if (/draft|review/.test(status)) {
      const section = /^## 5\.[\s\S]*?(?=^### 5\.1)/m.exec(index)?.[0] ?? '';
      if (!section.includes(path.basename(file))) {
        errors.push(`${file}:1 has status ${status} but is not listed in docs/README.md §5`);
      }
    }
  }
}

function checkLinks() {
  for (const file of markdown) {
    const text = read(file);
    // Blank out code so that examples are not checked; keep line numbers.
    const prose = text
      .replace(/^(`{3,})[^\n]*\n[\s\S]*?^\1`*[ \t]*$/gm, (block) => block.replace(/[^\n]/g, ''))
      .replace(/`[^`\n]*`/g, (code) => ' '.repeat(code.length));
    const targets = [...prose.matchAll(/\]\(([^)\s]+)\)/g)];
    const frontMatter = /^---\r?\n[\s\S]*?\r?\n---/.exec(text)?.[0] ?? '';
    targets.push(...frontMatter.matchAll(/^ +- (\.{1,2}\/\S+)/gm));
    for (const match of targets) {
      const [target, anchor] = decodeURI(match[1]).split('#');
      if (/^[a-z][a-z+.-]*:/i.test(target)) continue;
      const resolved = target === '' ? file : path.posix.join(path.posix.dirname(file), target);
      const exists = existsSync(path.join(root, resolved));
      if (!exists || (anchor && resolved.endsWith('.md') && !anchors(resolved).has(anchor))) {
        const line = text.slice(0, match.index).split('\n').length;
        errors.push(`${file}:${line} broken link: ${match[1]}`);
      }
    }
  }
}

// Prefix -> file that defines it (docs/README.md §6.1). Prefixes defined in several files are not checked.
const definitions = {
  FR: 'docs/01-requirements/srs.md',
  BR: 'docs/01-requirements/srs.md',
  NFR: 'docs/01-requirements/quality-attributes.md',
  QS: 'docs/01-requirements/quality-attributes.md',
  RV: 'docs/02-architecture/design-review-log.md',
  FM: 'docs/02-architecture/failure-modes.md',
  INV: 'docs/03-design/domain-model.md',
  EVT: 'docs/03-design/events-catalog.md',
  CG: 'docs/03-design/coding-guidelines.md',
  TH: 'docs/05-security-privacy/threat-model.md',
  SEC: 'docs/05-security-privacy/security-requirements.md',
  SLO: 'docs/06-operations/observability-and-slos.md',
  CE: 'docs/07-quality/performance-and-chaos-plan.md',
  STORY: 'docs/08-delivery/backlog.md',
  EP: 'docs/08-delivery/backlog.md',
  RB: 'docs/06-operations/runbooks.md',
  RISK: 'docs/08-delivery/risks.md',
  OQ: 'docs/README.md',
};

// IDs that the documents deliberately keep free for later.
const reserved = ['EVT-019', 'EVT-023', 'EP-20'];

function checkIds() {
  const known = new Set([
    ...reserved,
    ...files.flatMap((file) => /^docs\/04-decisions\/(ADR-\d{4})-/.exec(file)?.[1] ?? []),
  ]);
  for (const [prefix, file] of Object.entries(definitions)) {
    // An ID is defined where it starts a table row, a heading or a paragraph, or as "`ID`: text" in a cell.
    const pattern = new RegExp(
      `^(?:\\| *|#+ +|- +)?(?:\\*\\*|\`)*(${prefix}-\\d+)\\b|\`(${prefix}-\\d+)\`: `,
      'gm',
    );
    for (const match of read(file).matchAll(pattern)) known.add(match[1] ?? match[2]);
  }
  const reference = new RegExp(
    `(?<![\\w-])(?:${[...Object.keys(definitions), 'ADR'].join('|')})-\\d+\\b`,
    'g',
  );
  for (const file of [...markdown, ...contracts, 'docs/08-delivery/backlog.csv']) {
    read(file)
      .split('\n')
      .forEach((line, index) => {
        for (const [id] of line.matchAll(reference)) {
          if (!known.has(id)) errors.push(`${file}:${index + 1} undefined ID: ${id}`);
        }
      });
  }
}

function checkContracts() {
  let parseDocument;
  try {
    ({ parseDocument } = createRequire(path.join(import.meta.dirname, '../web/package.json'))(
      'yaml',
    ));
  } catch {
    errors.push('Package "yaml" is not installed; run: npm --prefix web ci');
    return;
  }
  const parsed = new Map();
  for (const file of contracts) {
    if (file.endsWith('.json')) {
      try {
        parsed.set(file, JSON.parse(read(file)));
      } catch (error) {
        errors.push(`${file} ${error.message}`);
      }
      continue;
    }
    const document = parseDocument(read(file));
    for (const error of document.errors) errors.push(`${file} ${error.message.split('\n')[0]}`);
    if (document.errors.length === 0) parsed.set(file, document.toJS());
  }

  const resolves = (from, ref) => {
    const [target, pointer = ''] = ref.split('#');
    const file = target ? path.posix.join(path.posix.dirname(from), target) : from;
    if (!parsed.has(file)) return contracts.includes(file); // A file that does not parse is already reported.
    return pointer
      .split('/')
      .slice(1)
      .map((key) => decodeURIComponent(key).replaceAll('~1', '/').replaceAll('~0', '~'))
      .reduce((node, key) => node?.[key], parsed.get(file));
  };
  const visit = (file, node) => {
    if (node === null || typeof node !== 'object') return;
    const ref = node.$ref;
    if (typeof ref === 'string' && !/^https?:/.test(ref) && !resolves(file, ref)) {
      errors.push(`${file} unresolved $ref: ${ref}`);
    }
    Object.values(node).forEach((child) => visit(file, child));
  };
  for (const [file, content] of parsed) visit(file, content);
}

function parseCsv(text) {
  const rows = [[]];
  for (const [, quoted, plain, end] of text.matchAll(
    /(?:"((?:[^"]|"")*)"|([^",\r\n]*))(,|\r?\n|$)/g,
  )) {
    rows.at(-1).push(quoted?.replaceAll('""', '"') ?? plain);
    if (end === '') break;
    if (end !== ',') rows.push([]);
  }
  return rows.filter((row) => row.length > 1);
}

function checkBacklog() {
  const plain = (cell) =>
    cell
      .replace(/\[([^\]]*)\]\([^)]*\)/g, '$1')
      .replace(/[`*]/g, '')
      .replace(/^—$/, '')
      .trim();
  const columns = [
    'ID',
    'epic',
    'title',
    'acceptance criteria',
    'estimate',
    'depends',
    'milestone',
    'trace',
    'priority',
  ];
  const stories = new Map(
    read('docs/08-delivery/backlog.md')
      .split('\n')
      .filter((line) => line.startsWith('| STORY-'))
      .map((line) => line.trim().slice(2, -2).split(' | ').map(plain))
      .map((row) => [row[0], row]),
  );
  const csv = new Map(
    parseCsv(read('docs/08-delivery/backlog.csv'))
      .slice(1)
      .map((row) => [row[0], row.map(plain)]),
  );
  for (const id of new Set([...stories.keys(), ...csv.keys()])) {
    if (!stories.has(id) || !csv.has(id)) {
      errors.push(`${id} is only in backlog.${stories.has(id) ? 'md' : 'csv'}`);
      continue;
    }
    columns.forEach((column, index) => {
      if (stories.get(id)[index] !== csv.get(id)[index]) {
        errors.push(`${id} ${column} differs between backlog.md and backlog.csv`);
      }
    });
  }
}

checkFrontMatter();
checkLinks();
checkIds();
checkContracts();
checkBacklog();

if (errors.length > 0) {
  console.error(`${errors.length} documentation error(s):\n${errors.slice(0, 50).join('\n')}`);
  process.exitCode = 1;
} else {
  console.log(
    `Documentation OK: ${markdown.length} Markdown files, ${contracts.length} contract files.`,
  );
}
