// design.md §2: components use the names of tokens.css, never a literal colour. Files are read with Node, so this is
// outside src/ like design-values.test.ts.
import { globSync, readFileSync } from 'node:fs';
import path from 'node:path';
import ts from 'typescript';
import { expect, test } from 'vitest';

const src = path.join(import.meta.dirname, '../src');
const TOKENS = 'shared/styles/tokens.css';

// CSS Color 4: §6.1 named colours, §6.2 system colours. `transparent` and `currentcolor` are allowed everywhere.
const named = new Set(
  `aliceblue antiquewhite aqua aquamarine azure beige bisque black blanchedalmond blue blueviolet brown burlywood
  cadetblue chartreuse chocolate coral cornflowerblue cornsilk crimson cyan darkblue darkcyan darkgoldenrod darkgray
  darkgreen darkgrey darkkhaki darkmagenta darkolivegreen darkorange darkorchid darkred darksalmon darkseagreen
  darkslateblue darkslategray darkslategrey darkturquoise darkviolet deeppink deepskyblue dimgray dimgrey dodgerblue
  firebrick floralwhite forestgreen fuchsia gainsboro ghostwhite gold goldenrod gray green greenyellow grey honeydew
  hotpink indianred indigo ivory khaki lavender lavenderblush lawngreen lemonchiffon lightblue lightcoral lightcyan
  lightgoldenrodyellow lightgray lightgreen lightgrey lightpink lightsalmon lightseagreen lightskyblue lightslategray
  lightslategrey lightsteelblue lightyellow lime limegreen linen magenta maroon mediumaquamarine mediumblue
  mediumorchid mediumpurple mediumseagreen mediumslateblue mediumspringgreen mediumturquoise mediumvioletred
  midnightblue mintcream mistyrose moccasin navajowhite navy oldlace olive olivedrab orange orangered orchid
  palegoldenrod palegreen paleturquoise palevioletred papayawhip peachpuff peru pink plum powderblue purple
  rebeccapurple red rosybrown royalblue saddlebrown salmon sandybrown seagreen seashell sienna silver skyblue slateblue
  slategray slategrey snow springgreen steelblue tan teal thistle tomato turquoise violet wheat white whitesmoke yellow
  yellowgreen`.split(/\s+/),
);
const system = new Set(
  `accentcolor accentcolortext activetext buttonborder buttonface buttontext canvas canvastext field fieldtext graytext
  highlight highlighttext linktext mark marktext selecteditem selecteditemtext visitedtext`.split(
    /\s+/,
  ),
);
const both = new Set([...named, ...system]);

const NOTATION =
  /#(?:[\da-f]{8}|[\da-f]{6}|[\da-f]{3,4})(?![\w-])|(?<![\w-])(?:rgba?|hsla?|hwb|lab|lch|oklab|oklch|color)\([^)]*\)?/gi;

/** Colours written as words: not part of a longer name (`--red`, `white-space`) and not a function (`tan()`). */
const words = (value: string, names: Set<string>) =>
  (value.match(/(?<![\w-])[a-z]+(?![\w(-])/gi) ?? []).filter((word) =>
    names.has(word.toLowerCase()),
  );

function inDeclarations(css: string, names: Set<string>) {
  return [...css.matchAll(/[\w-]+\s*:([^;{}]+)(?=[;}])/g)].flatMap(([, value = '']) => [
    ...(value.match(NOTATION) ?? []),
    ...words(value, names),
  ]);
}

function inCss(text: string) {
  const css = text.replace(/\/\*[^]*?\*\/|url\([^)]*\)|"[^"]*"|'[^']*'/g, ' ');
  const found: string[] = [];
  let rest = '';
  let from = 0;
  for (const { index } of css.matchAll(/@media[^{]*forced-colors:\s*active[^{]*\{/g)) {
    let end = css.indexOf('{', index) + 1;
    for (let depth = 1; depth > 0 && end < css.length; end++) {
      depth += css[end] === '{' ? 1 : css[end] === '}' ? -1 : 0;
    }
    rest += css.slice(from, index);
    // The system colours are the right ones here.
    found.push(...inDeclarations(css.slice(css.indexOf('{', index) + 1, end), named));
    from = end;
  }
  return [...found, ...inDeclarations(rest + css.slice(from), both)];
}

/** Only strings count, so a comment or a word in the code is no colour. */
function inTsx(text: string) {
  const found: string[] = [];
  function visit(node: ts.Node, property: string) {
    let context = property;
    if (ts.isPropertyAssignment(node) || ts.isJsxAttribute(node)) context = node.name.getText();
    if (
      ts.isStringLiteralLike(node) ||
      ts.isTemplateHead(node) ||
      ts.isTemplateMiddleOrTemplateTail(node)
    ) {
      found.push(...(node.text.match(NOTATION) ?? []));
      // Elsewhere "gold" may be a word of a sentence; a string that is nothing but a colour is one.
      const isStyle = /colou?r|fill|stroke|background|border|outline|shadow/i.test(context);
      if (isStyle || /^\s*\w+\s*$/.test(node.text)) found.push(...words(node.text, both));
    }
    node.forEachChild((child) => {
      visit(child, context);
    });
  }
  visit(ts.createSourceFile('file.tsx', text, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX), '');
  return found;
}

const literalColours = (file: string, text: string) =>
  file.endsWith('.css') ? inCss(text) : inTsx(text);

test('no file under src/ writes a colour of its own', () => {
  const files = globSync('**/*.{css,tsx}', { cwd: src }).map((file) => file.replaceAll('\\', '/'));
  expect(files).toContain(TOKENS);
  expect(files.length).toBeGreaterThan(20);

  const found = files
    .filter((file) => file !== TOKENS)
    .map(
      (file) => [file, literalColours(file, readFileSync(path.join(src, file), 'utf8'))] as const,
    )
    .filter(([, colours]) => colours.length > 0);
  expect(Object.fromEntries(found)).toEqual({});
});

test.each([
  ['a.css', '.a { color: #fff; }', ['#fff']],
  ['a.css', '.a { border: 1px solid #A3211A80 }', ['#A3211A80']],
  ['a.css', '.a { --x: rgb(0 0 0 / 50%); }', ['rgb(0 0 0 / 50%)']],
  ['a.css', '.a { color: hsl(210, 50%, 40%); }', ['hsl(210, 50%, 40%)']],
  ['a.css', '.a { color: oklch(0.6 0.1 250); }', ['oklch(0.6 0.1 250)']],
  ['a.css', '.a:hover { background: White; }', ['White']],
  ['a.css', '.a { color: color-mix(in srgb, var(--accent), red); }', ['red']],
  ['a.css', '.a { color: CanvasText; }', ['CanvasText']],
  [
    'a.css',
    '@media (forced-colors: active) { .a { fill: red; } } .b { fill: Canvas; }',
    ['red', 'Canvas'],
  ],
  ['a.tsx', 'const a = <path fill="#263d63" />;', ['#263d63']],
  ['a.tsx', "const a = <p style={{ border: '1px solid red' }} />;", ['red']],
  ['a.tsx', "const a = <path stroke={on ? 'teal' : 'none'} />;", ['teal']],
  ['a.tsx', 'const a = `0 0 ${x} rgba(0,0,0,.5)`;', ['rgba(0,0,0,.5)']],
])('%s with %s is reported', (file, text, colours) => {
  expect(literalColours(file, text)).toEqual(colours);
});

test.each([
  ['a.css', '.a { color: var(--ink); border-color: transparent; stroke: currentcolor; }'],
  ['a.css', '.red:hover, #fade { white-space: nowrap; width: calc(1px * tan(45deg)); }'],
  ['a.css', "/* red #fff */ .a { background: url('/red.svg#fff'); color: var(--red); }"],
  ['a.css', '@media (forced-colors: active) { .a { fill: CanvasText; } .b { fill: Canvas; } }'],
  ['a.tsx', '// red #fff\nconst a = <p className={styles.red} title="A red one">red</p>;'],
])('%s with %s is allowed', (file, text) => {
  expect(literalColours(file, text)).toEqual([]);
});
