import { useEffect, useSyncExternalStore } from 'react';
import { MOST_LINKS, readLinks, type LinkRequest } from '../api/files';
import type { Problem } from '../api/problem';
import type { LocalStore } from '../sync/store';
import { useEngine } from './engine';

/** ASSUMPTION: rows that come on screen together ask together. */
const TOGETHER = 30;
/** A link that is about to expire might do so before the picture is there. */
const MARGIN = 30_000;
/** ASSUMPTION, as in sync/core/retry.ts. */
const FIRST_RETRY = 1_000;
const LONGEST_RETRY = 30_000;
/** ASSUMPTION: so many of the own pictures that were sent last stay in memory. */
const MOST_PREVIEWS = 30;

interface Link {
  /** Null: this user may not read it, or there is nothing to show. */
  url: string | null;
  until: number;
}
type Variant = LinkRequest['variant'];

function createListeners() {
  const listeners = new Set<() => void>();
  return {
    tell: () => {
      for (const listener of listeners) listener();
    },
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
  };
}

/**
 * Links to the pictures on screen. An `<img>` cannot send the access token, so the page asks for links that work without
 * it for 5 minutes (flow F09), for all that come on screen together.
 */
function createLinks(isActive: () => boolean) {
  const { tell, subscribe } = createListeners();
  const links = new Map<string, Link>();
  /** How many places show each of them now. */
  const shown = new Map<string, number>();
  let timer: ReturnType<typeof setTimeout> | undefined;
  let failures = 0;

  const isFresh = (key: string) => (links.get(key)?.until ?? 0) > Date.now();
  function askIn(milliseconds: number) {
    timer ??= setTimeout(() => {
      timer = undefined;
      void ask();
    }, milliseconds);
  }

  async function ask() {
    const missing = [...shown.keys()].filter((key) => !isFresh(key));
    if (missing.length === 0 || !isActive()) return;
    const keys = missing.slice(0, MOST_LINKS);
    const { data, problem } = await readLinks(
      keys.map((key) => {
        const [attachment_id = '', variant] = key.split(' ');
        return { attachment_id, variant: variant as Variant };
      }),
    );
    if (!isActive()) return;
    if (data === null) {
      failures++;
      const pause = Math.min(FIRST_RETRY * 2 ** (failures - 1), LONGEST_RETRY);
      askIn(Math.max(pause, (problem.retryAfterSeconds ?? 0) * 1_000));
      return;
    }
    failures = 0;
    for (const key of keys) {
      const [id, variant] = key.split(' ');
      const found = data.find((item) => item.attachment.id === id && item.variant === variant);
      const until = found?.expires_at == null ? Date.now() + 60_000 : Date.parse(found.expires_at);
      // By the clock of this computer, which may be wrong: then a picture that fails asks again.
      links.set(key, { url: found?.url ?? null, until: until - MARGIN });
    }
    tell();
    if (missing.length > keys.length) askIn(0);
  }

  const onOnline = () => {
    clearTimeout(timer);
    timer = undefined;
    askIn(0);
  };

  return {
    subscribe,
    of: (key: string | null) => (key === null ? undefined : links.get(key)?.url),
    /** The picture comes on screen; the returned function says that it has gone. */
    show(key: string) {
      if (shown.size === 0) addEventListener('online', onOnline);
      shown.set(key, (shown.get(key) ?? 0) + 1);
      if (!isFresh(key)) {
        // What is on screen elsewhere was loaded with it and stays.
        if (links.has(key) && shown.get(key) === 1) links.delete(key);
        askIn(TOGETHER);
      }
      return () => {
        const count = (shown.get(key) ?? 1) - 1;
        if (count > 0) shown.set(key, count);
        else shown.delete(key);
        if (shown.size === 0) removeEventListener('online', onOnline);
      };
    },
    /** The picture did not come. */
    renew(key: string) {
      links.delete(key);
      tell();
      askIn(TOGETHER);
    },
  };
}

/** Small copies of the own pictures, until and after the server has them, so that nothing flickers. */
function createPreviews(store: LocalStore) {
  const { tell, subscribe } = createListeners();
  const urls = new Map<string, string>();
  const add = (key: string, image: Blob) => {
    if (urls.has(key)) return;
    urls.set(key, URL.createObjectURL(image));
    for (const [oldest, url] of urls) {
      if (urls.size <= MOST_PREVIEWS) break;
      urls.delete(oldest);
      URL.revokeObjectURL(url);
    }
    tell();
  };
  return {
    subscribe,
    of: (key: string | null) => (key === null ? undefined : urls.get(key)),
    add,
    /** From an earlier visit, or from another tab. */
    async load(key: string) {
      if (urls.has(key)) return;
      const stored = await store.pending_files.get(key);
      if (stored?.preview !== undefined) add(key, stored.preview);
    },
    clear() {
      for (const url of urls.values()) URL.revokeObjectURL(url);
      urls.clear();
    },
  };
}

/** Everything about files that is only in the memory of this tab, and goes with it. */
export const createFiles = (store: LocalStore, isActive: () => boolean) => ({
  links: createLinks(isActive),
  previews: createPreviews(store),
});
export type Files = ReturnType<typeof createFiles>;

export interface Shown {
  /** Undefined: not known yet. Null: there is nothing to show. */
  url: string | null | undefined;
  /** It did not load. */
  renew: () => void;
}

/** The address of a picture on screen. `version`: another one asks again. Null for nothing to show. */
export function usePictureLink(
  id: string | null | undefined,
  variant: Variant,
  version = '',
): Shown {
  const { links } = useEngine().files;
  const key = id == null ? null : `${id} ${variant} ${version}`;
  useEffect(() => (key === null ? undefined : links.show(key)), [links, key]);
  const url = useSyncExternalStore(links.subscribe, () => links.of(key));
  return {
    url,
    renew: () => {
      if (key !== null) links.renew(key);
    },
  };
}

/** The small copy of an own picture that this browser has sent, by its `client_msg_id`. */
export function usePreviewOf(key: string | null, isWaiting: boolean) {
  const { previews } = useEngine().files;
  useEffect(() => {
    if (key !== null && isWaiting) void previews.load(key).catch(() => undefined);
  }, [previews, key, isWaiting]);
  return useSyncExternalStore(previews.subscribe, () => previews.of(key));
}

/** Saves a file. The browser takes it from a link that says so, and the page stays. */
export async function download(id: string): Promise<Problem | null> {
  const { data, problem } = await readLinks([
    { attachment_id: id, variant: 'original', download: true },
  ]);
  if (problem !== null) return problem;
  const url = data[0]?.url;
  if (url == null) return { code: 'file.gone' };
  const link = document.createElement('a');
  link.href = url;
  link.rel = 'noreferrer';
  link.click();
  return null;
}
