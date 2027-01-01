/** ASSUMPTION: from one tab to another there is a moment in which neither is visible. Nobody has to hear of it. */
const PAUSE = 1_000;
/** The gateway says at most once per second that it drops frames (realtime-protocol §12). */
const UNTIL_REPEATED = 2_000;

/**
 * Whether somebody has this browser in front of them (BR-020), in the tab with the connection: that is so while any of the
 * tabs is visible. The gateway hears only of changes, and takes a new connection for hidden until it is told.
 */
export function createVisibility(send: (state: 'visible' | 'hidden') => void) {
  /** The visible tabs, and whether each has said nothing since the last round. */
  const visible = new Map<string, { isSilent: boolean }>();
  let isConnected = false;
  let told: 'visible' | 'hidden' = 'hidden';
  let timer: ReturnType<typeof setTimeout> | undefined;
  let repetition: ReturnType<typeof setTimeout> | undefined;

  function say(state: 'visible' | 'hidden') {
    if (!isConnected || told === state) return;
    told = state;
    send(state);
  }
  function update() {
    clearTimeout(timer);
    timer = undefined;
    if (visible.size > 0) say('visible');
    else if (told === 'visible') {
      timer = setTimeout(() => {
        say('hidden');
      }, PAUSE);
    }
  }

  return {
    /** What a tab says about itself, also again. */
    set(tab: string, isVisible: boolean) {
      if (isVisible) visible.set(tab, { isSilent: false });
      else visible.delete(tab);
      update();
    },
    /** There is a new connection, which knows nothing yet. */
    begin() {
      isConnected = true;
      told = 'hidden';
      update();
    },
    end() {
      isConnected = false;
      clearTimeout(repetition);
      told = 'hidden';
      update();
    },
    /** The gateway has dropped frames unread, and nobody knows which. */
    repeat() {
      clearTimeout(repetition);
      if (!isConnected) return;
      repetition = setTimeout(() => {
        send(told);
      }, UNTIL_REPEATED);
    },
    /** Another tab may have known more, or less: all of them say it again. */
    forget() {
      visible.clear();
      update();
    },
    /** Forgets the tabs that have said nothing since the last time: one that has crashed cannot say that it goes. */
    sweep() {
      for (const [tab, state] of visible) {
        if (state.isSilent) visible.delete(tab);
        state.isSilent = true;
      }
      update();
    },
  };
}
