// Provides gitleaks (MIT), the version of .github/workflows/ci.yml. The hashes come from checksums.txt of the release: when
// updating, change the version, every hash and the workflow.
import { getReleaseTool } from './release-tool.mjs';

const version = '8.30.1';
const archive = (name, hash) => [
  `https://github.com/gitleaks/gitleaks/releases/download/v${version}/gitleaks_${version}_${name}`,
  hash,
];
export const archives = {
  'linux-x64': archive(
    'linux_x64.tar.gz',
    '551f6fc83ea457d62a0d98237cbad105af8d557003051f41f3e7ca7b3f2470eb',
  ),
  'linux-arm64': archive(
    'linux_arm64.tar.gz',
    'e4a487ee7ccd7d3a7f7ec08657610aa3606637dab924210b3aee62570fb4b080',
  ),
  'darwin-x64': archive(
    'darwin_x64.tar.gz',
    'dfe101a4db2255fc85120ac7f3d25e4342c3c20cf749f2c20a18081af1952709',
  ),
  'darwin-arm64': archive(
    'darwin_arm64.tar.gz',
    'b40ab0ae55c505963e365f271a8d3846efbc170aa17f2607f13df610a9aeb6a5',
  ),
  'win32-x64': archive(
    'windows_x64.zip',
    'd29144deff3a68aa93ced33dddf84b7fdc26070add4aa0f4513094c8332afc4e',
  ),
  'win32-arm64': archive(
    'windows_arm64.zip',
    'b95f5e4f5c425cedca7ee203d9afd29597e692c4924a12ed42f970537c72cc0f',
  ),
};

/**
 * @param {string} cache folder that keeps it
 * @returns {Promise<string>} the path of the program
 */
export const getGitleaks = (cache) => getReleaseTool('gitleaks', version, archives, cache);
