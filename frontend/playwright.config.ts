import { defineConfig, devices } from '@playwright/test';

/**
 * Playwright E2E for GTS Portal — the first full-stack integration test
 * (plan Task 14). The suite assumes a RUNNING stack; it does not start
 * anything itself:
 *
 *   docker compose up -d            # Postgres + Keycloak (dev realm)
 *   dotnet run --project backend/src/Portal.Api   (launch profile "http")
 *   npm run dev                     (frontend/)
 *   npx playwright test
 *
 * `scripts/run-e2e.ps1` orchestrates exactly that (starting and tearing
 * down what it started) and `npm run e2e:stack` is its npm entry point.
 * CI runs the same shape with service containers instead of compose
 * (.github/workflows/ci.yml, e2e job — manual-dispatch gated).
 *
 * Cross-browser per design §10: the desktop viewport (1280×800) runs on
 * Chromium, Firefox AND WebKit; the mobile project (iPhone 13, 390×844)
 * runs on Chromium and WebKit (WebKit ≈ iOS Safari, the phone that
 * matters for the 16px-input and touch-target rules).
 *
 * workers > 1 is safe: the only server-state-touching flow (Role Admin's
 * grant/revoke) writes a userSub UNIQUE PER PROJECT
 * (`e2e-<project>-sub-…`), so two projects can never race the same
 * `user_sub_app_roles` row (the unique index the real-Postgres suite
 * proved concurrent PUTs can trip).
 */

const baseURL = process.env.E2E_BASE_URL ?? 'http://localhost:5173';

export default defineConfig({
  testDir: './e2e',
  /* Serial inside a file: each spec is a user journey whose steps depend
     on each other (login → act → assert). Parallelism comes from projects
     and files. */
  fullyParallel: false,
  workers: 2,
  /* A stray `--only-project` on CI would silently run a subset and report
     green; failing fast on `--only` keeps the matrix honest there. */
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : [['list']],
  timeout: 60_000,
  expect: { timeout: 10_000 },
  use: {
    baseURL,
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'off',
  },
  projects: [
    {
      name: 'desktop-chromium',
      use: { ...devices['Desktop Chrome'], viewport: { width: 1280, height: 800 } },
    },
    {
      name: 'desktop-firefox',
      use: { ...devices['Desktop Firefox'], viewport: { width: 1280, height: 800 } },
    },
    {
      name: 'desktop-webkit',
      use: { ...devices['Desktop Safari'], viewport: { width: 1280, height: 800 } },
    },
    {
      name: 'mobile-chromium',
      use: { ...devices['iPhone 13'] },
    },
    {
      name: 'mobile-webkit',
      use: { ...devices['iPhone 13'], browserName: 'webkit' },
    },
  ],
});
