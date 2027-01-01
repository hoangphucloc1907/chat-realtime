import { askForUpload, completeUpload, upload } from '../api/files';
import type { Problem } from '../api/problem';
import { isTemporary } from './core/retry';

interface File {
  name: string;
  mime: string;
  size: number;
}

/** ASSUMPTION: so many parts are told, or every tab would draw the conversation again with each piece that arrives. */
const STEPS = 50;

/**
 * Brings the files of waiting messages to the storage. Only what has arrived completely is worth keeping, so a tab that
 * takes over begins again; what was uploaded for nothing is deleted by the server after a day (ADR-0012).
 */
export function createUploads(tell: (key: string, part: number | null) => void) {
  const running = new Map<string, AbortController>();
  /** Everything was sent, but no answer to the report has come: only that is asked again. */
  const arrived = new Map<string, string>();

  /** Returns the ID of the file once the server has looked at it. Never throws. */
  async function run(
    key: string,
    file: File,
    content: Blob,
    lost: AbortSignal,
  ): Promise<{ id: string; problem: null } | { id: null; problem: Problem }> {
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, lost]);
    running.set(key, controller);
    let told = -1;
    const progress = (part: number) => {
      const step = Math.floor(part * STEPS);
      if (step === told) return;
      told = step;
      tell(key, part);
    };
    try {
      let id = arrived.get(key);
      if (id === undefined) {
        progress(0);
        const { data: form, problem } = await askForUpload(file, 'message', signal);
        if (problem !== null) return { id: null, problem };
        const failure = await upload(form, content, progress, signal);
        if (failure !== null) return { id: null, problem: failure };
        id = form.id;
        arrived.set(key, id);
      }
      const { problem } = await completeUpload(id, signal);
      // Otherwise the same question may still be answered.
      if (problem === null || !isTemporary(problem)) arrived.delete(key);
      if (problem === null) return { id, problem };
      // It is not there, whatever the storage has said: once more from the beginning.
      const isMissing = problem.code === 'attachment.not_uploaded' || problem.code === 'not_found';
      return { id: null, problem: isMissing ? { code: 'upload.refused' } : problem };
    } finally {
      running.delete(key);
      tell(key, null);
    }
  }

  return {
    run,
    running: () => [...running.keys()],
    /** Nobody wants it any more, or this tab stops. */
    cancel(key: string) {
      running.get(key)?.abort();
      arrived.delete(key);
    },
    cancelAll() {
      for (const controller of running.values()) controller.abort();
    },
  };
}
