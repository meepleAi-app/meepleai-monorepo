/**
 * Playwright config for the Storybook specs under `e2e/storybook/`.
 *
 * Two kinds of spec use it, and only one is a CI gate:
 *
 * - CI GATE (#5413): the `storybook-smoke` job of `.github/workflows/ci.yml` runs
 *   `diagnostic.snapshot.spec.ts` (the stories in its `STORIES`, no screenshot) and
 *   `all-stories.render.spec.ts` (the first story of every story file), naming
 *   both files. They check that stories render, not how they look.
 * - LOCAL DEVELOPER TOOL — the screenshot specs, DESCOPED FROM CI on 2026-07-15
 *   (#2063). Committed baselines are `*-win32.png` (Windows), but CI runs on
 *   ubuntu-latest, so they never produced a real signal. Run them locally on
 *   Windows to catch visual regressions during development:
 *     pnpm test:storybook:snapshots
 *   Promoting them back to a CI gate requires Linux baselines (Docker/CI-generated).
 *   See docs/for-developers/frontend/page-mock-story-pattern.md § "Visual gate descope".
 *
 * Builds the Storybook static artifact and serves it via http-server on port 6007
 * (avoids collision with `pnpm storybook` dev server on 6006). Runs snapshot
 * specs under `e2e/storybook/*.snapshot.spec.ts`.
 *
 * Threshold: 5% area diff (DEC-4 scope), 1440x900 desktop, light theme only.
 *
 * Refs:
 *   - Spec:  docs/superpowers/specs/2026-06-09-ds-17-phase-2-design.md
 *   - Plan:  docs/superpowers/plans/2026-06-09-ds-17-phase-2-implementation-plan.md
 *   - Sub-issue: #2095 (DS-17-8-v2)
 *   - Umbrella: #2063
 */

import { defineConfig, devices } from '@playwright/test';

export default defineConfig({
  testDir: './e2e/storybook',
  // `*.render.spec.ts`: the sweep that renders every story file (#5413), the CI guard.
  testMatch: ['*.snapshot.spec.ts', '*.render.spec.ts'],
  // Visual snapshots prefer sequential to avoid flakey diffs from parallel render races.
  fullyParallel: false,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 2 : 0,
  workers: 1,
  // `list` in CI too: the sweep prints one `[storybook-sweep]` line per run and per
  // broken story, and the job log is where they are read (#5413).
  reporter: process.env.CI ? [['list'], ['github'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL: 'http://127.0.0.1:6007',
    trace: 'retain-on-failure',
    // Force consistent rendering env (mitigates font/locale drift; DEC-4 scope).
    locale: 'en-US',
    timezoneId: 'UTC',
    colorScheme: 'light',
  },
  expect: {
    toHaveScreenshot: {
      // 5% area threshold per umbrella DEC-4.
      maxDiffPixelRatio: 0.05,
      // Per-pixel tolerance (Playwright default); balances anti-aliasing differences
      // across Chromium versions.
      threshold: 0.2,
      animations: 'disabled',
    },
  },
  projects: [
    {
      name: 'storybook-desktop',
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 1440, height: 900 },
      },
    },
  ],
  webServer: {
    command: 'pnpm build-storybook && pnpm exec http-server storybook-static -p 6007 -s',
    url: 'http://127.0.0.1:6007',
    // build-storybook took 7 min 40 s on a Windows dev box on 2026-12-20 (#5413),
    // well past the ~2-3 min this used to assume: 10 min, and the CI step allows for it.
    timeout: 10 * 60 * 1000,
    reuseExistingServer: !process.env.CI,
  },
});
