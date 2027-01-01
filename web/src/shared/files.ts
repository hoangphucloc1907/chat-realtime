// What may be sent (BR-012), as the server decides it (FileTypes.cs). Asked before anything is uploaded, so that somebody
// learns at once that a file cannot be sent; whether the content is what the name says, only the server finds out.

export const MOST_BYTES = 25 * 1024 * 1024;

const OFFICE = 'application/vnd.openxmlformats-officedocument.';

/** By the end of the name: many systems know no type for a file, or another one, as for CSV where Excel is installed. */
const types: Record<string, string> = {
  jpg: 'image/jpeg',
  jpeg: 'image/jpeg',
  png: 'image/png',
  webp: 'image/webp',
  gif: 'image/gif',
  pdf: 'application/pdf',
  docx: `${OFFICE}wordprocessingml.document`,
  xlsx: `${OFFICE}spreadsheetml.sheet`,
  pptx: `${OFFICE}presentationml.presentation`,
  txt: 'text/plain',
  csv: 'text/csv',
  zip: 'application/zip',
};
const PICTURES = ['jpg', 'jpeg', 'png', 'webp', 'gif'];

const dotted = (endings: string[]) => endings.map((ending) => `.${ending}`).join(',');
/** For the `accept` of an input. */
export const ALL_FILES = dotted(Object.keys(types));
export const ONLY_PICTURES = dotted(PICTURES);

const endingOf = (name: string) => /\.([^.]+)$/.exec(name)?.[1]?.toLowerCase() ?? '';

/** Null for a type that cannot be sent. */
export function typeOf({ name, type }: { name: string; type: string }): string | null {
  const ending = endingOf(name);
  if (Object.hasOwn(types, ending)) return types[ending] ?? null;
  return ending === '' && Object.values(types).includes(type) ? type : null;
}

export const isPicture = (mime: string | undefined) => mime?.startsWith('image/') === true;

/** What people call the type: the end of the name in capital letters. */
export function kindOf(name: string, mime: string | undefined): string {
  const ending = endingOf(name);
  if (Object.hasOwn(types, ending)) return ending.toUpperCase();
  const known = Object.entries(types).find(([, type]) => type === mime);
  return (known?.[0] ?? ending).toUpperCase();
}

export type Obstacle = 'type' | 'video' | 'size' | 'empty';

/** Why a file cannot be sent; null when nothing is known against it. */
export function obstacleOf(file: { name: string; type: string; size: number }): Obstacle | null {
  if (typeOf(file) === null) return file.type.startsWith('video/') ? 'video' : 'type';
  if (file.size === 0) return 'empty';
  return file.size > MOST_BYTES ? 'size' : null;
}

/** How large a picture is when it is shown upright; null when the browser cannot read it. */
export function measure(file: Blob): Promise<{ width: number; height: number } | null> {
  const url = URL.createObjectURL(file);
  const image = new Image();
  return new Promise<{ width: number; height: number } | null>((resolve) => {
    image.onload = () => {
      const { naturalWidth: width, naturalHeight: height } = image;
      resolve(width > 0 && height > 0 ? { width, height } : null);
    };
    image.onerror = () => {
      resolve(null);
    };
    image.src = url;
  }).finally(() => {
    URL.revokeObjectURL(url);
  });
}
