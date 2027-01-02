// CI runs the browser tests in three parts, each on a machine of its own; `CHATCORE_PART` names one. Without it
// everything runs. Divided by files and not with `--shard`, which counts tests: the slow ones are in a few files.
//
// Seconds of test time on 2027-01-02: 370, 372 and 374. Move a file when one part takes much longer than the others.

const NAMED: Readonly<Record<string, readonly string[]>> = {
  reading: ['new-messages', 'read-state', 'mute'],
  tabs: ['tabs', 'presence', 'attachments', 'installable'],
};
/** Every file that is not named above, so a new one always runs. */
const REST = 'rest';

export const PARTS: readonly string[] = [...Object.keys(NAMED), REST];

const toFiles = (names: readonly string[]) => names.map((name) => `${name}.e2e.ts`);

/** The files of one part, as the configuration of Playwright wants them. */
export function findFiles(part = ''): { testMatch: string[]; testIgnore: string[] } {
  if (part === '') return { testMatch: ['*.e2e.ts'], testIgnore: [] };
  if (part === REST)
    return { testMatch: ['*.e2e.ts'], testIgnore: toFiles(Object.values(NAMED).flat()) };
  const names = NAMED[part];
  if (names === undefined)
    throw new Error(`CHATCORE_PART knows ${PARTS.join(', ')}, not "${part}".`);
  return { testMatch: toFiles(names), testIgnore: [] };
}
