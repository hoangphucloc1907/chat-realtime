import { useEffect, useRef, useState } from 'react';
import type { Problem } from '../../api/problem';

/**
 * Runs one request at a time: a second submit while one is running is ignored. So is an answer that arrives after the
 * user has left the screen, or it would take them away from what they do now.
 */
export function useRequest() {
  const running = useRef(false);
  const onScreen = useRef(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<Problem | null>(null);

  useEffect(() => {
    onScreen.current = true;
    return () => {
      onScreen.current = false;
    };
  }, []);

  async function run(send: () => Promise<Problem | null>, onSuccess: () => void) {
    if (running.current) return;
    running.current = true;
    setBusy(true);
    setProblem(null);
    const result = await send();
    running.current = false;
    setBusy(false);
    setProblem(result);
    if (result === null && onScreen.current) onSuccess();
  }

  return { busy, problem, run };
}
