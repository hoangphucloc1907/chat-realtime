import { defineConfig, devices } from '@playwright/test';

// Tests in a real browser against the real API: the built client (with its CSP) in front of the Compose environment.
// Start that first with CHATCORE_APP_URL=http://localhost:4173, the only origin that may refresh a session.
const url = 'http://localhost:4173';

export default defineConfig({
  testDir: 'e2e',
  testMatch: '*.e2e.ts',
  fullyParallel: true,
  workers: 4,
  timeout: 60_000,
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
  webServer: {
    command: 'npx vite build && npx vite preview --port 4173 --strictPort',
    url,
  },
});
