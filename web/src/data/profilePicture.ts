import { useEffect, useRef, useState } from 'react';
import { askForUpload, completeUpload, readFile, setOwnPicture, upload } from '../api/files';
import type { Problem } from '../api/problem';
import { session } from '../api/session';
import { isPicture, obstacleOf, typeOf } from '../shared/files';

/** ASSUMPTION: a picture is ready within a second or two; a computer with much to do gets this long. */
const PAUSE = 500;
const LONGEST = 90_000;

export type PictureStep =
  | { name: 'idle'; problem: Problem | null }
  | { name: 'uploading'; part: number }
  | { name: 'processing' };

const aborted = (signal: AbortSignal) => signal.aborted;

/** Uploads the profile picture of this user, waits until it is ready and sets it. Ends when the page is left. */
export function useProfilePicture() {
  const [step, setStep] = useState<PictureStep>({ name: 'idle', problem: null });
  /** What was chosen, as long as it is not stored. */
  const [chosen, setChosen] = useState<Blob | null>(null);
  const running = useRef<AbortController>(null);
  useEffect(() => () => running.current?.abort(), []);

  async function run(work: (signal: AbortSignal) => Promise<Problem | null>) {
    running.current?.abort();
    const mine = new AbortController();
    running.current = mine;
    const problem = await work(mine.signal);
    if (aborted(mine.signal)) return;
    setChosen(null);
    setStep({ name: 'idle', problem });
  }

  async function set(id: string | null) {
    const { data, problem } = await setOwnPicture(id);
    if (data !== null) session.update(data);
    return problem;
  }

  function choose(file: File) {
    const mime = typeOf(file);
    const obstacle = obstacleOf(file);
    void run(async (signal) => {
      if (mime === null || !isPicture(mime)) return { code: 'picture.type' };
      if (obstacle !== null)
        return { code: obstacle === 'empty' ? 'file.empty' : 'attachment.too_large' };
      setChosen(file);
      setStep({ name: 'uploading', part: 0 });
      const { name, size } = file;
      const form = await askForUpload({ name, mime, size }, 'avatar', signal);
      if (form.data === null) return form.problem;
      const failure = await upload(
        form.data,
        file,
        (part) => {
          if (!aborted(signal)) setStep({ name: 'uploading', part });
        },
        signal,
      );
      if (failure !== null || aborted(signal)) return failure;
      setStep({ name: 'processing' });
      const { id } = form.data;
      const { problem } = await completeUpload(id, signal);
      if (problem !== null) return problem;
      const end = Date.now() + LONGEST;
      while (!aborted(signal) && Date.now() < end) {
        const { data } = await readFile(id);
        if (data?.status === 'rejected') return { code: 'attachment.rejected' };
        if (data?.status === 'ready') return aborted(signal) ? null : set(id);
        await new Promise((resolve) => setTimeout(resolve, PAUSE));
      }
      return { code: 'picture.slow' };
    });
  }

  return {
    step,
    chosen,
    choose,
    remove: () => void run(() => set(null)),
    cancel: () => {
      running.current?.abort();
      setChosen(null);
      setStep({ name: 'idle', problem: null });
    },
  };
}
