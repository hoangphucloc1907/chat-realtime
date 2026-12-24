// CG-42, CG-43: dependency direction between the folders in src/.
// Only relative imports are checked; extend this rule when adding a path alias.
import path from 'node:path';

// A layer may import any layer after it, never one before it.
const LAYERS = ['app', 'features', 'data', 'sync', 'api', 'shared'];

/** @param {string} target absolute path */
function locate(srcDir, target) {
  const relative = path.relative(srcDir, target);
  if (relative.startsWith('..') || path.isAbsolute(relative)) return null;
  const [layer, slice] = relative.split(path.sep);
  return { layer, slice, rank: LAYERS.indexOf(layer) };
}

/** @type {import('eslint').Rule.RuleModule} */
export const importBoundaries = {
  meta: {
    type: 'problem',
    schema: [],
    messages: {
      direction:
        'CG-42: {{from}}/ must not import {{to}}/. Allowed direction: app → features → data → sync → api → shared.',
      crossFeature:
        "CG-42: feature '{{from}}' must not import feature '{{to}}'; compose them in app/ or move the common part to data/ or shared/.",
      core: 'CG-43: sync/core/ may only import from sync/core/ and api/generated/.',
    },
  },
  create(context) {
    const srcDir = path.join(context.cwd, 'src');
    const from = locate(srcDir, context.filename);
    if (from === null || from.rank === -1) return {};

    function check(source) {
      if (typeof source?.value !== 'string' || !source.value.startsWith('.')) return;
      const to = locate(srcDir, path.resolve(path.dirname(context.filename), source.value));
      if (to === null) return;

      const report = (messageId, data) => {
        context.report({ node: source, messageId, data });
      };
      if (from.layer === 'sync' && from.slice === 'core') {
        const allowed =
          (to.layer === 'sync' && to.slice === 'core') ||
          (to.layer === 'api' && to.slice === 'generated');
        if (!allowed) report('core');
      } else if (to.rank !== -1 && to.rank < from.rank) {
        report('direction', { from: from.layer, to: to.layer });
      } else if (from.layer === 'features' && to.layer === 'features' && from.slice !== to.slice) {
        report('crossFeature', { from: from.slice, to: to.slice ?? '' });
      }
    }

    return {
      ImportDeclaration: (node) => check(node.source),
      ExportNamedDeclaration: (node) => check(node.source),
      ExportAllDeclaration: (node) => check(node.source),
      ImportExpression: (node) => check(node.source),
      TSImportType: (node) => check(node.source),
    };
  },
};
