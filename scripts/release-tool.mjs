// Provides a program that has no npm package. The archive of its release is downloaded once and checked against a hash.
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, mkdtempSync, renameSync, rmSync, writeFileSync } from 'node:fs';
import path from 'node:path';

const isWindows = process.platform === 'win32';
// The one of Windows also reads zip files. Under Git Bash, and so in a git hook, plain `tar` is another program.
const tar = isWindows ? path.join(process.env.SystemRoot, 'System32/tar.exe') : 'tar';

/**
 * @param {string} name of the program
 * @param {Record<string, [url: string, sha256: string]>} archives by platform, such as `linux-x64`
 * @param {string} cache folder that keeps it
 * @returns {Promise<string>} the path of the program
 */
export async function getReleaseTool(name, version, archives, cache) {
  const folder = path.join(cache, `${name}-${version}`);
  const program = path.join(folder, isWindows ? `${name}.exe` : name);
  if (existsSync(program)) return program;

  const platform = `${process.platform}-${process.arch}`;
  if (!Object.hasOwn(archives, platform)) throw new Error(`No ${name} for ${platform}`);
  const [url, hash] = archives[platform];
  const archive = verify(await download(url), hash);

  // Unpacked elsewhere and then renamed: another process may be doing the same.
  mkdirSync(cache, { recursive: true });
  const temporary = mkdtempSync(path.join(cache, `${name}-`));
  writeFileSync(path.join(temporary, 'archive'), archive);
  execFileSync(tar, ['-xf', 'archive'], { cwd: temporary });
  rmSync(path.join(temporary, 'archive'));
  try {
    renameSync(temporary, folder);
  } catch (error) {
    if (existsSync(program)) rmSync(temporary, { recursive: true });
    else if (existsSync(folder)) {
      // Damaged: a virus scanner may have taken only the program.
      rmSync(folder, { recursive: true });
      renameSync(temporary, folder);
    } else throw error;
  }
  return program;
}

async function download(url) {
  try {
    const response = await fetch(url, { signal: AbortSignal.timeout(60_000) });
    if (!response.ok) throw new Error(String(response.status));
    return Buffer.from(await response.arrayBuffer());
  } catch (error) {
    throw new Error(`Cannot download ${url}: ${error.cause?.code ?? error.message}`);
  }
}

/** Returns the content, or throws when it is not the expected one. */
export function verify(content, sha256) {
  const actual = createHash('sha256').update(content).digest('hex');
  if (actual !== sha256) throw new Error(`SHA-256 is ${actual}, expected ${sha256}`);
  return content;
}
