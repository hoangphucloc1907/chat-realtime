import { useRef, useState } from 'react';
import type { Problem } from '../../api/problem';

/** Runs one request at a time: a second submit while one is running is ignored. */
export function useRequest() {
  const running = useRef(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<Problem | null>(null);

  async function run(send: () => Promise<Problem | null>, onSuccess: () => void) {
    if (running.current) return;
    running.current = true;
    setBusy(true);
    setProblem(null);
    const result = await send();
    running.current = false;
    setBusy(false);
    setProblem(result);
    if (result === null) onSuccess();
  }

  return { busy, problem, run };
}
