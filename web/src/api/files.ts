import { authorized } from './authorized';
import type { Schema } from './generated/contract';
import { resultOf, type Problem, type Result } from './problem';

export type FileInfo = Schema<'AttachmentInfo'>;

const timeout = () => AbortSignal.timeout(20_000);
/** ASSUMPTION: an upload that does not move for so long has lost its connection. However long all of it takes. */
const STILL = 30_000;

/** Where the bytes of one file go; for 10 minutes (ADR-0012). */
export interface UploadForm {
  id: string;
  url: string;
  fields: Record<string, string>;
}

export async function askForUpload(
  file: { name: string; mime: string; size: number },
  purpose: 'message' | 'avatar',
  signal: AbortSignal,
): Promise<Result<UploadForm>> {
  const { data, problem } = await resultOf(
    authorized.POST('/v1/attachments', {
      body: { name: file.name, mime: file.mime, size_bytes: file.size, purpose },
      signal: AbortSignal.any([timeout(), signal]),
    }),
  );
  if (problem !== null) return { data: null, problem: closed(problem) };
  // Something in between may answer 200 with a page of its own.
  const { attachment, upload } = data as Partial<typeof data>;
  return typeof attachment?.id === 'string' && typeof upload?.url === 'string'
    ? { data: { id: attachment.id, url: upload.url, fields: upload.fields }, problem: null }
    : { data: null, problem: { code: 'unknown' } };
}

/** The flag is off. The general text for 404 is the one of the registration. */
const closed = (problem: Problem): Problem =>
  problem.code === 'not_found' ? { ...problem, code: 'files.closed' } : problem;

/**
 * Sends the bytes to the storage, which is another origin and gets no token. Not with `fetch`, which does not say how much
 * has arrived. `tell` gets a part from 0 to 1.
 */
export function upload(
  { url, fields }: UploadForm,
  file: Blob,
  tell: (part: number) => void,
  signal: AbortSignal,
): Promise<Problem | null> {
  return new Promise((resolve) => {
    const request = new XMLHttpRequest();
    let timer: ReturnType<typeof setTimeout> | undefined;
    const abort = () => {
      request.abort();
    };
    const end = (problem: Problem | null) => {
      clearTimeout(timer);
      signal.removeEventListener('abort', abort);
      resolve(problem);
    };
    const moves = () => {
      clearTimeout(timer);
      timer = setTimeout(abort, STILL);
    };
    request.upload.onprogress = ({ loaded, total }) => {
      moves();
      if (total > 0) tell(loaded / total);
    };
    request.onload = () => {
      const { status } = request;
      if (status >= 200 && status < 300) end(null);
      // The form has expired, or the storage does not want the file. A new form finds out which.
      else if (status < 500) end({ code: 'upload.refused' });
      else end({ code: 'unknown', status });
    };
    request.onerror = request.onabort = () => {
      end({ code: 'network' });
    };
    if (signal.aborted) {
      end({ code: 'network' });
      return;
    }
    signal.addEventListener('abort', abort);
    const form = new FormData();
    for (const [name, value] of Object.entries(fields)) form.append(name, value);
    form.append('file', file); // The storage ignores what comes after it.
    request.open('POST', url);
    request.send(form);
    moves();
  });
}

/** Everything has arrived: the server looks at it and says what it is. Safe to repeat. */
export async function completeUpload(id: string, signal: AbortSignal): Promise<Result<FileInfo>> {
  const result = await resultOf(
    authorized.POST('/v1/attachments/{attachment_id}/complete', {
      params: { path: { attachment_id: id } },
      signal: AbortSignal.any([timeout(), signal]),
    }),
  );
  if (result.problem !== null) return result;
  if (typeof result.data.status !== 'string') return { data: null, problem: { code: 'unknown' } };
  return result.data.status === 'rejected'
    ? { data: null, problem: { code: 'attachment.rejected', status: 422 } }
    : result;
}

export const readFile = (id: string) =>
  resultOf(
    authorized.GET('/v1/attachments/{attachment_id}', {
      params: { path: { attachment_id: id } },
      signal: timeout(),
    }),
  );

export interface LinkRequest {
  attachment_id: string;
  variant: 'original' | 'thumbnail';
  download?: boolean;
}
/** The server takes this many in one request. */
export const MOST_LINKS = 50;

/** Links that work without the token, for 5 minutes. Files that this user may not read are missing in the answer. */
export async function readLinks(items: LinkRequest[]) {
  const result = await resultOf(
    authorized.POST('/v1/attachments/links', { body: { items }, signal: timeout() }),
  );
  if (result.problem !== null) return { data: null, problem: closed(result.problem) };
  return Array.isArray(result.data.items)
    ? { data: result.data.items, problem: null }
    : { data: null, problem: { code: 'unknown' } };
}

/** The picture of this user, or none. Returns what the server has stored. */
export async function setOwnPicture(id: string | null): Promise<Result<Schema<'Me'>>> {
  const result = await resultOf(
    authorized.PATCH('/v1/me', { body: { avatar_attachment_id: id }, signal: timeout() }),
  );
  if (result.problem === null)
    return typeof result.data.id === 'string'
      ? result
      : { data: null, problem: { code: 'unknown' } };
  return result.problem.code === 'not_found'
    ? { data: null, problem: { ...result.problem, code: 'profile.closed' } }
    : result;
}

export type { Problem };
