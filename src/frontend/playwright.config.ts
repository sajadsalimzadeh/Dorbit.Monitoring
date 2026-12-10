import { defineConfig, devices } from '@playwright/test';
const baseURL = `http://127.0.0.1:${process.env.DORBIT_E2E_PORT ?? '5199'}`;

export default defineConfig({
  testDir: './e2e', testMatch: '**/*.spec.ts', workers: 1, fullyParallel: false,
  timeout: 30000, expect: { timeout: 10000 },
  reporter: [['list'], ['html', { open: 'never' }]],
  use: { baseURL, trace: 'retain-on-failure', screenshot: 'only-on-failure' },
  projects: [{ name: 'desktop', use: { ...devices['Desktop Chrome'], channel: process.env.PLAYWRIGHT_CHANNEL ?? (process.platform === 'win32' ? 'msedge' : undefined) } }],
  webServer: { command: 'node e2e/server.mjs', url: baseURL + '/health', reuseExistingServer: false, timeout: 30000 },
});
