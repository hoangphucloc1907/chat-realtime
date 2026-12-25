// Shortens the output of a failed command for the Stop hook. The integration tests write long logs, so the names of the
// failed .NET tests come first, then their reasons, then the end of the output.
const maxEnd = 4000;
const maxReason = 700;
const maxReasons = 6000;

export function summarize(output) {
  const text = output.replace(/\u001b\[[\d;]*m/g, '').trim();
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
