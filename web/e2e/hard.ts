// The hard mode of the browser tests, switched on by `CHATCORE_HARD`: a machine or a network on a bad day. A test that
// waits for the right thing passes here as well; one that only waits long enough for a fast machine does not.
//
//   slow    the browser gets every answer of the API 700 to 800 ms late; the WebSocket stays fast, so events come first
//   reread  the page asks for its list again every second, as if the network had come back
//   cpu     the processor of every page is 6 times slower
//
// CHATCORE_HARD=slow,cpu npm run test:e2e

const ALL = ['slow', 'reread', 'cpu'] as const;
const wanted = (process.env.CHATCORE_HARD ?? '').split(',').filter((name) => name !== '');
for (const name of wanted)
  if (!ALL.some((each) => each === name))
    throw new Error(`CHATCORE_HARD knows ${ALL.join(', ')}, not "${name}".`);

export const HARD: ReadonlySet<string> = new Set(wanted);
