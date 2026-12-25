// Provides oasdiff (Apache-2.0). The hashes come from checksums.txt of the release: when updating, change the version and
// every hash.
import path from 'node:path';
import { getReleaseTool } from './release-tool.mjs';

const version = '1.46.0';
const archive = (name, hash) => [
  `https://github.com/oasdiff/oasdiff/releases/download/v${version}/oasdiff_${version}_${name}.tar.gz`,
  hash,
];
const darwin = archive(
  'darwin_all',
  'a3e21a4d715f4b53ab2cef7cc5c8ec3da5916eefb60c318bf34a829ec0ab05ec',
);
const archives = {
  'linux-x64': archive(
    'linux_amd64',
    'f426537c8798109d096d2b72e63b02bfcc1de03f3b732c215032b872f76b39c9',
  ),
  'linux-arm64': archive(
    'linux_arm64',
    '10b4eaab5e1f43021a9963b9087710b0603c430cb14b24c5897568cffce275a9',
  ),
  'darwin-x64': darwin,
  'darwin-arm64': darwin,
  'win32-x64': archive(
    'windows_amd64',
    '972b2ebd524e16100839f1e476f4844df4fa2e3ed88ccbabc3e5406eb48a5474',
  ),
};
// Ignored by git, and emptied by `npm ci`.
const cache = path.join(import.meta.dirname, '../web/node_modules/.cache');

/** @returns {Promise<string>} the path of the program */
export const getOasdiff = () => getReleaseTool('oasdiff', version, archives, cache);
