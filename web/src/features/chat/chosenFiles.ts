import { useState } from 'react';
import type { Chosen, Thread } from '../../data/threads';
import { isPicture, obstacleOf, typeOf } from '../../shared/files';
import { previewOf } from '../../shared/preview';

/** The files above the input. They stay there, like what is written, while somebody looks at another conversation. */
export function useChosenFiles(thread: Thread) {
  const [chosen, setChosen] = useState(thread.chosen);

  function keep(next: Chosen[]) {
    thread.keepChosen(next);
    setChosen(next);
  }

  function add(files: readonly File[]) {
    keep([...thread.chosen(), ...files.map(choose)]);
  }

  return {
    chosen,
    add,
    remove: (key: string) => {
      keep(thread.chosen().filter((each) => each.key !== key));
    },
    /** Takes all of them out, and returns them. */
    take: () => {
      const all = thread.chosen();
      keep([]);
      return all;
    },
    putBack: (all: Chosen[]) => {
      keep([...all, ...thread.chosen()]);
    },
  };
}
export type ChosenFiles = ReturnType<typeof useChosenFiles>;

export function choose(file: File): Chosen {
  const mime = typeOf(file);
  const obstacle = obstacleOf(file);
  const preview =
    mime !== null && obstacle === null && isPicture(mime) ? previewOf(file) : Promise.resolve(null);
  return { key: crypto.randomUUID(), file, mime: mime ?? '', obstacle, preview };
}
