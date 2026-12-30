import { defineConfig, devices } from '@playwright/test';

const PORT = Number(process.env.DEMO_PORT ?? 3100);

/** Browser tests against the demo API (demo/api.mjs). `npm run test:e2e` starts both servers. */
export default defineConfig({
  testDir: 'e2e',
  outputDir: '.probe/e2e',
  // The demo API has one basket for everyone, so the tests that sign in must not overlap.
  workers: 1,
  timeout: 20_000,
  expect: { timeout: 6_000 },
  retries: process.env.CI ? 1 : 0,
  reporter: [['list']],
  use: {
    baseURL: `http://localhost:${PORT}`,
    locale: 'ka-GE',
    // A test would otherwise measure a colour in the middle of a transition.
    contextOptions: { reducedMotion: 'reduce' },
    launchOptions: { executablePath: process.env.CHROME_PATH },
    screenshot: 'only-on-failure',
  },
  projects: [
    { name: 'desktop', use: { ...devices['Desktop Chrome'], viewport: { width: 1280, height: 800 } }, testIgnore: /phone\.spec/ },
    { name: 'phone', use: { ...devices['Pixel 7'] }, testMatch: /(phone|pages)\.spec/ },
  ],
  webServer: {
    command: process.env.REDIS_URL ? 'node demo/start.mjs --built' : 'npm run demo',
    url: `http://localhost:${PORT}/api/health/live`,
    reuseExistingServer: !process.env.CI,
    timeout: 60_000,
  },
});
