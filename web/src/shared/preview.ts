/** ASSUMPTION: as large as the thumbnails of the server. */
const MOST = 640;

export interface Preview {
  /** Of the picture as it is shown. */
  width: number;
  height: number;
  /** A small still copy. */
  image: Blob;
}

/** A small copy of a picture that somebody has chosen, also of a moving one. Null when the browser cannot read it. */
export async function previewOf(file: Blob): Promise<Preview | null> {
  try {
    const picture = await createImageBitmap(file); // Upright, as the camera was held.
    const { width, height } = picture;
    const scale = Math.min(1, MOST / Math.max(width, height));
    const canvas = document.createElement('canvas');
    canvas.width = Math.max(1, Math.round(width * scale));
    canvas.height = Math.max(1, Math.round(height * scale));
    const context = canvas.getContext('2d');
    if (context === null) return null;
    context.imageSmoothingQuality = 'high';
    context.drawImage(picture, 0, 0, canvas.width, canvas.height);
    picture.close();
    const image = await new Promise<Blob | null>((resolve) => {
      canvas.toBlob(resolve, 'image/webp', 0.85);
    });
    return image && { width, height, image };
  } catch {
    return null;
  }
}
