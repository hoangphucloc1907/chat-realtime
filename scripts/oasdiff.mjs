// Provides oasdiff (Apache-2.0), which has no npm package. The archive is downloaded once and checked against the hash
// below, which comes from checksums.txt of the release: when updating, change the version and every hash.
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, mkdtempSync, renameSync, rmSync, writeFileSync } from 'node:fs';
import path from 'node:path';

const version = '1.46.0';
const archives = {
  'linux-x64': ['linux_amd64', 'f426537c8798109d096d2b72e63b02bfcc1de03f3b732c215032b872f76b39c9'],
  'linux-arm64': [
    'linux_arm64',
    '10b4eaab5e1f43021a9963b9087710b0603c430cb14b24c5897568cffce275a9',
  ],
  'darwin-x64': ['darwin_all', 'a3e21a4d715f4b53ab2cef7cc5c8ec3da5916eefb60c318bf34a829ec0ab05ec'],
  'darwin-arm64': [
    'darwin_all',
    'a3e21a4d715f4b53ab2cef7cc5c8ec3da5916eefb60c318bf34a829ec0ab05ec',
  ],
  'win32-x64': [
    'windows_amd64',
    '972b2ebd524e16100839f1e476f4844df4fa2e3ed88ccbabc3e5406eb48a5474',
  ],
};
// Ignored by git, and emptied by `npm ci`.
const cache = path.join(import.meta.dirname, '../web/node_modules/.cache');

/** @returns {Promise<string>} the path of the program */
export async function getOasdiff() {
  const platform = `${process.platform}-${process.arch}`;
  if (!Object.hasOwn(archives, platform)) throw new Error(`No oasdiff for ${platform}`);
  const [name, hash] = archives[platform];
  const folder = path.join(cache, `oasdiff-${version}`);
  const program = path.join(folder, process.platform === 'win32' ? 'oasdiff.exe' : 'oasdiff');
  if (existsSync(program)) return program;

  const url = `https://github.com/oasdiff/oasdiff/releases/download/v${version}/oasdiff_${version}_${name}.tar.gz`;
  const response = await fetch(url, { signal: AbortSignal.timeout(60_000) });
  if (!response.ok) throw new Error(`${url}: ${response.status}`);
  const archive = verify(Buffer.from(await response.arrayBuffer()), hash);

  // Unpacked elsewhere and then renamed: another process may be doing the same.
  mkdirSync(cache, { recursive: true });
  const temporary = mkdtempSync(path.join(cache, 'oasdiff-'));
  writeFileSync(path.join(temporary, 'archive.tar.gz'), archive);
  execFileSync('tar', ['-xzf', 'archive.tar.gz'], { cwd: temporary });
  rmSync(path.join(temporary, 'archive.tar.gz'));
  try {
    renameSync(temporary, folder);
  } catch (error) {
    rmSync(temporary, { recursive: true });
    if (!existsSync(program)) throw error;
  }
  return program;
}

/** Returns the content, or throws when it is not the expected one. */
export function verify(content, sha256) {
  const actual = createHash('sha256').update(content).digest('hex');
  if (actual !== sha256) throw new Error(`oasdiff: SHA-256 is ${actual}, expected ${sha256}`);
  return content;
}
