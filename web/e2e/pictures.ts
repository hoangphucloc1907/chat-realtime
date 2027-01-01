import { crc32, deflateSync } from 'node:zlib';

/** A PNG of one colour, as a program writes it. */
export function picture(width: number, height: number, color: [number, number, number]) {
  const chunk = (type: string, data: Buffer) => {
    const content = Buffer.concat([Buffer.from(type), data]);
    const [length, sum] = [Buffer.alloc(4), Buffer.alloc(4)];
    length.writeUInt32BE(data.length);
    sum.writeUInt32BE(crc32(content));
    return Buffer.concat([length, content, sum]);
  };
  const head = Buffer.alloc(13);
  head.writeUInt32BE(width);
  head.writeUInt32BE(height, 4);
  head.set([8, 2], 8);
  const row = Buffer.concat([Buffer.from([0]), Buffer.alloc(width * 3, Buffer.from(color))]);
  const rows = Buffer.concat(Array.from({ length: height }, () => row));
  return Buffer.concat([
    Buffer.from('89504e470d0a1a0a', 'hex'),
    chunk('IHDR', head),
    chunk('IDAT', deflateSync(rows)),
    chunk('IEND', Buffer.alloc(0)),
  ]);
}

/** A PDF that the server accepts, of about this size. */
export const pdf = (bytes = 2_000) => Buffer.from(`%PDF-1.4\n${'x'.repeat(bytes)}`);

/** Two frames, 64 × 48 pixels, black and white. */
export const gif = () => {
  const frame = (color: number) => {
    // Without compression: a clear code after every 100 pixels keeps the codes 3 bits long.
    const codes: number[] = [];
    for (let pixel = 0; pixel < 64 * 48; pixel++) {
      if (pixel % 2 === 0) codes.push(4);
      codes.push(color);
    }
    codes.push(5);
    const bytes: number[] = [];
    let [bits, count] = [0, 0];
    for (const code of codes) {
      bits |= code << count;
      count += 3;
      while (count >= 8) {
        bytes.push(bits & 255);
        bits >>= 8;
        count -= 8;
      }
    }
    if (count > 0) bytes.push(bits & 255);
    const blocks: number[] = [];
    for (let start = 0; start < bytes.length; start += 255) {
      const block = bytes.slice(start, start + 255);
      blocks.push(block.length, ...block);
    }
    // Shown for half a second, then the image itself.
    return [0x21, 0xf9, 4, 4, 50, 0, 0, 0, 0x2c, 0, 0, 0, 0, 64, 0, 48, 0, 0, 2, ...blocks, 0];
  };
  const colors = [0, 0, 0, 255, 255, 255, 0, 0, 0, 0, 0, 0];
  const loop = [0x21, 0xff, 11, ...Buffer.from('NETSCAPE2.0'), 3, 1, 0, 0, 0];
  return Buffer.from([
    ...Buffer.from('GIF89a'),
    ...[64, 0, 48, 0, 0x91, 0, 0],
    ...colors,
    ...loop,
    ...frame(0),
    ...frame(1),
    0x3b,
  ]);
};
