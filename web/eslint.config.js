// Lint rules for the web client: docs/03-design/coding-guidelines.md CG-40, CG-41, CG-62.
import comments from '@eslint-community/eslint-plugin-eslint-comments/configs';
import js from '@eslint/js';
import { defineConfig, globalIgnores } from 'eslint/config';
import jsxA11y from 'eslint-plugin-jsx-a11y-x';
import reactHooks from 'eslint-plugin-react-hooks';
import globals from 'globals';
import tseslint from 'typescript-eslint';
import { importBoundaries } from './eslint/import-boundaries.js';

const reactImports = {
  group: ['react', 'react/*', 'react-dom', 'react-dom/*'],
  message: 'CG-43: sync/ must not import React.',
};
const dexieImports = {
  group: ['dexie', 'dexie/*', 'dexie-react-hooks'],
  message: 'CG-44: only data/ and sync/ use Dexie; the UI reads through hooks in data/.',
};

export default defineConfig([
  // rule-samples/ is linted by scripts/check-rule-samples.mjs, from inside that folder.
  globalIgnores(['dist', 'src/api/generated', 'rule-samples']),
  // CG-14: disabling lint must name the exact rule and the reason.
  comments.recommended,
  {
    linterOptions: { reportUnusedDisableDirectives: 'error' },
    rules: { '@eslint-community/eslint-comments/require-description': 'error' },
  },
  {
    files: ['**/*.{ts,tsx}'],
    extends: [
      js.configs.recommended,
      tseslint.configs.strictTypeChecked,
      tseslint.configs.stylisticTypeChecked,
      // Includes the React Compiler rules (CG-62).
      reactHooks.configs.flat.recommended,
      // CG-47: accessible by screen reader and keyboard.
      jsxA11y.configs.recommended,
    ],
    languageOptions: {
      globals: globals.browser,
      parserOptions: {
        projectService: true,
        tsconfigRootDir: import.meta.dirname,
      },
    },
    rules: {
      // SEC-010: never render raw HTML. Core rule instead of eslint-plugin-react (no ESLint 10 support yet).
      'no-restricted-syntax': [
        'error',
        {
          selector:
            "JSXAttribute[name.name='dangerouslySetInnerHTML'], Property[key.name='dangerouslySetInnerHTML']",
          message: 'SEC-010: do not use dangerouslySetInnerHTML; render content as text nodes.',
        },
        {
          selector:
            "AssignmentExpression[left.property.name=/^(innerHTML|outerHTML)$/], CallExpression[callee.property.name='insertAdjacentHTML']",
          message: 'SEC-010: do not insert raw HTML into the DOM; use textContent or React.',
        },
      ],
      // CG-40: @ts-ignore is forbidden; @ts-expect-error needs a reason.
      '@typescript-eslint/ban-ts-comment': [
        'error',
        { 'ts-ignore': true, 'ts-expect-error': 'allow-with-description' },
      ],
    },
  },
  {
    // CG-42, CG-43: dependency direction between layers; features do not import each other.
    files: ['src/**/*.{ts,tsx}'],
    plugins: { chatcore: { rules: { 'import-boundaries': importBoundaries } } },
    rules: { 'chatcore/import-boundaries': 'error' },
  },
  {
    // CG-43: the sync engine is plain TypeScript.
    files: ['src/sync/**/*.{ts,tsx}'],
    rules: { 'no-restricted-imports': ['error', { patterns: [reactImports] }] },
  },
  {
    // CG-43: sync/core/ is pure functions. This block overrides the one above, so it repeats the React rule.
    files: ['src/sync/core/**/*.{ts,tsx}'],
    rules: {
      'no-restricted-imports': ['error', { patterns: [reactImports, dexieImports] }],
      'no-restricted-globals': [
        'error',
        ...[
          'fetch',
          'WebSocket',
          'indexedDB',
          'BroadcastChannel',
          'navigator',
          'localStorage',
          'sessionStorage',
          'Date',
          'performance',
          'crypto',
          'setTimeout',
          'setInterval',
          'window',
          'self',
          'globalThis',
        ].map((name) => ({
          name,
          message: 'CG-43: sync/core/ is pure; take this value as a parameter.',
        })),
      ],
      'no-restricted-properties': [
        'error',
        { object: 'Math', property: 'random', message: 'CG-43: sync/core/ must be deterministic.' },
      ],
    },
  },
  {
    // CG-44: only data/ and sync/ know about Dexie.
    files: ['src/{app,features,api,shared}/**/*.{ts,tsx}'],
    rules: { 'no-restricted-imports': ['error', { patterns: [dexieImports] }] },
  },
  {
    // CG-44: UI and hooks do not call the network directly.
    files: ['src/{app,features,data,shared}/**/*.{ts,tsx}'],
    rules: {
      'no-restricted-globals': [
        'error',
        { name: 'fetch', message: 'CG-44: go through api/ or sync/.' },
        { name: 'WebSocket', message: 'CG-44: only sync/ opens a WebSocket.' },
      ],
    },
  },
  {
    files: ['**/*.js'],
    extends: [js.configs.recommended],
    languageOptions: { globals: globals.node },
  },
  {
    // Scripts the page loads as they are, without the build.
    files: ['public/**/*.js'],
    languageOptions: { globals: globals.browser, sourceType: 'script' },
  },
]);
