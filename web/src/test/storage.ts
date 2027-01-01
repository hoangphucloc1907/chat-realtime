// @ts-expect-error -- The code of the browser has no types of Node, and the tests run in it.
import { Blob as NodeBlob, File as NodeFile } from 'node:buffer';
import { vi } from 'vitest';

/** An upload to the storage, in the hands of the test. */
export class FakeUpload {
  static all: FakeUpload[] = [];
  /** What the storage answers by itself; null: the test does it. */
  static answer: number | 'lost' | null = 204;
  static get last() {
    const last = FakeUpload.all.at(-1);
    if (last === undefined) throw new Error('Nothing was uploaded');
    return last;
  }
  status = 0;
  url = '';
  form: FormData | null = null;
  isAborted = false;
  upload: { onprogress: ((event: { loaded: number; total: number }) => void) | null } = {
    onprogress: null,
  };
  onload: (() => void) | null = null;
  onerror: (() => void) | null = null;
  onabort: (() => void) | null = null;
  constructor() {
    FakeUpload.all.push(this);
  }
  open(_: string, url: string) {
    this.url = url;
  }
  send(form: FormData) {
    this.form = form;
    const { answer } = FakeUpload;
    if (answer !== null)
      queueMicrotask(() => {
        this.end(answer);
      });
  }
  abort() {
    if (this.isAborted) return;
    this.isAborted = true;
    this.onabort?.();
  }
  reach(part: number) {
    this.upload.onprogress?.({ loaded: part * 100, total: 100 });
  }
  end(answer: number | 'lost') {
    if (this.isAborted) return;
    if (answer === 'lost') {
      this.onerror?.();
      return;
    }
    this.status = answer;
    this.onload?.();
  }
}

export function startStorage() {
  FakeUpload.all = [];
  FakeUpload.answer = 204;
  vi.stubGlobal('XMLHttpRequest', FakeUpload);
}

/** One that the local store of the tests can copy, which those of happy-dom cannot be. */
export const blob = (text: string) => new (NodeBlob as typeof Blob)([text]);
export const file = (name: string, type: string, text = 'x') =>
  new (NodeFile as typeof File)(text === '' ? [] : [text], name, { type });
