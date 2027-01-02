import { defineConfig, devices } from '@playwright/test';
import { HARD } from './e2e/hard.ts';
import { findFiles } from './e2e/parts.ts';

// Tests in a real browser against the real API: the built client (with its CSP) in front of the Compose environment.
// Start that first with CHATCORE_APP_URL=http://localhost:4173, the only origin that may refresh a session.
const url = 'http://localhost:4173';
/** In front of the client when answers have to come late (e2e/hard.ts). */
const isSlow = HARD.has('slow');
const preview = (port: number) => ({
  command: `npx vite build && npx vite preview --port ${String(port)} --strictPort`,
  url: `http://localhost:${String(port)}`,
});

export default defineConfig({
  testDir: 'e2e',
  ...findFiles(process.env.CHATCORE_PART),
  fullyParallel: true,
  workers: 4,
  // Much more happens one after the other in the hard mode. The limits of the single steps stay the same.
  timeout: HARD.size > 0 ? 240_000 : 60_000,
  // No retries: a session that is lost once in a while is exactly what these tests look for.
  retries: 0,
  forbidOnly: Boolean(process.env.CI),
  reporter: 'list',
  use: {
    ...devices['Desktop Chrome'],
    baseURL: url,
    locale: 'en-US',
    // Not a trace: it would contain passwords and cookies.
    screenshot: 'only-on-failure',
  },
  webServer: isSlow
    ? [preview(4174), { command: 'node e2e/slowProxy.ts 4173 4174', url }]
    : preview(4173),
});
