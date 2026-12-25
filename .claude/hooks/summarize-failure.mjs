// Shortens the output of a failed command for the Stop hook. The integration tests write long logs, so the names of the
// failed .NET tests come first, then their reasons, then the end of the output.
const maxEnd = 4000;
const maxReason = 700;
const maxReasons = 6000;

const withoutColours = (output) => output.replace(/\u001b\[[\d;]*m/g, '');

export function summarize(output) {
  const text = withoutColours(output).trim();
  const tests = findFailedTests(text.split(/\r?\n/));
  if (tests.length === 0) return text.slice(-maxEnd);

  const reasons = [];
  let length = 0;
  for (const { name, reason } of tests) {
    length += reason.length;
    if (length > maxReasons) break;
    reasons.push(`${name}\n${reason}`);
  }
  const leftOut = tests.length - reasons.length;
  return [
    `${tests.length} failed test(s):`,
    ...tests.map(({ name }) => `- ${name}`),
    '',
    ...reasons,
    ...(leftOut > 0 ? [`(${leftOut} reasons left out)`] : []),
    '',
    text.slice(-500).replace(/^[^\n]*\n/, ''),
  ].join('\n');
}

// failed <name> (<duration>)
//   from <assembly>
//   <reason, one or more lines>
//     at <stack>
function findFailedTests(lines) {
  return lines.flatMap((line, index) => {
    const name = /^failed (.+) \((?:\d+(?:ms|s|m|h) ?)+\)$/.exec(line)?.[1];
    if (!name) return [];
    const reason = [];
    for (const next of lines.slice(index + 1)) {
      if (!/^\s/.test(next) || /^\s+Standard (output|error)/.test(next)) break;
      if (/^\s+from .+\)$/.test(next)) continue;
      reason.push(next);
      if (/^\s+at /.test(next)) break;
    }
    return [{ name, reason: reason.join('\n').slice(0, maxReason) }];
  });
}

/** How many tests ran, from the summaries of `dotnet test`, Vitest and `node --test`. Empty for other commands. */
export function findNumbers(output) {
  const text = withoutColours(output);
  const last = (pattern) => [...text.matchAll(pattern)].at(-1)?.[1];
  const count = (name) => last(new RegExp(`^\\s*(?:\u2139 )?${name}:? (\\d+)\\s*$`, 'gm'));
  const vitest = last(/^\s*Tests\s+(\d.*?)\s*$/gm);
  if (vitest) return [`Vitest: ${vitest}`];
  if (count('total')) {
    return [
      `dotnet test: ${count('total')} total, ${count('succeeded')} passed, ${count('failed')} failed, ${count('skipped')} skipped`,
    ];
  }
  if (count('tests'))
    return [
      `node --test: ${count('tests')} total, ${count('pass')} passed, ${count('fail')} failed`,
    ];
  return [];
}
