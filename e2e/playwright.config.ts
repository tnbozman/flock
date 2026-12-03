import { defineConfig, devices } from '@playwright/test'
import { env } from './support/env'

const ci = !!process.env.CI

/**
 * flock's journey tests. They run against a whole stack (flock, Postgres, Keycloak and the upstream
 * double), started with `docker compose -f compose.yaml -f compose.e2e.yaml up -d --build`. See docs/e2e.md.
 */
export default defineConfig({
  testDir: './journeys',
  globalSetup: './support/global-setup.ts',
  fullyParallel: true,
  forbidOnly: ci,
  // One retry in CI captures a second trace of a failure, but a journey that only passes on retry
  // still fails the run: flaky is a bug to fix, never green.
  retries: ci ? 1 : 0,
  failOnFlakyTests: ci,
  workers: ci ? 4 : undefined,
  timeout: 60_000,
  expect: { timeout: 10_000 },
  reporter: ci
    ? [['list'], ['github'], ['html', { open: 'never', outputFolder: 'playwright-report' }]]
    : [['list'], ['html', { open: 'never', outputFolder: 'playwright-report' }]],
  outputDir: 'test-results',
  use: {
    baseURL: env.flock,
    // The web app marks what tests look for with data-test="…" (the attribute the unit tests use too).
    testIdAttribute: 'data-test',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    // E2E_VIDEO=off where no ffmpeg matches this Playwright (some sandboxes); CI keeps video.
    video: process.env.E2E_VIDEO === 'off' ? 'off' : 'retain-on-failure',
    launchOptions: process.env.E2E_CHROMIUM ? { executablePath: process.env.E2E_CHROMIUM } : {},
  },
  projects: [
    { name: 'chromium', use: { ...devices['Desktop Chrome'] }, testIgnore: /settings\.spec\.ts/ },
    // Journeys that change a flock-wide setting run alone, once every other journey has finished,
    // so no journey sees a policy another one set.
    { name: 'flock-wide settings', use: { ...devices['Desktop Chrome'] }, testMatch: /settings\.spec\.ts/, dependencies: ['chromium'] },
  ],
})
