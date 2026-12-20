/**
 * DS-17 Phase 4 prelude — Storybook decorator regression test (sub-issue #2120).
 *
 * Verifies that pilot page-mock stories render WITHOUT provider/context errors.
 * Detected issues during Phase 4 prelude investigation:
 *   1. Duplicate preview.{ts,tsx} files loaded the wrong decorator chain
 *   2. Missing mockServiceWorker.js + staticDirs config in main.ts broke MSW init
 *   3. Missing nextjs navigation parameter broke usePathname/useRouter consumers
 *
 * If pilot stories regress to "Could not find required intl object",
 * "No QueryClient set", or "router mocks not available", this test fires.
 *
 * Refs:
 *   - Spec: docs/superpowers/specs/2026-06-10-ds-17-phase-4-prelude-intl-hardening-design.md
 *   - Umbrella: #2063
 */

import { test, expect } from '@playwright/test';

const STORIES = [
  { name: 'Button (primitive control)', slug: 'ui-button--default' },
  {
    name: 'Library Frame09 (pilot)',
    slug: 'pages-sp4-library-mockup-matrix--frame-09-all-grid-rail',
  },
  {
    name: 'Library Frame13 (pilot empty)',
    slug: 'pages-sp4-library-mockup-matrix--frame-13-empty-first-run',
  },
  {
    name: 'GameDetail Frame07 (pilot)',
    slug: 'pages-sp4-gamedetail-mockup-matrix--frame-07-desktop-own-info',
  },
  // DS-17 Phase C-1 auth cluster samples (#2160)
  {
    name: 'Auth Flow Frame01 Login (Phase C-1)',
    slug: 'pages-auth-auth-flow--frame-01-login',
  },
  {
    name: 'Auth Onboarding Frame02 Games (Phase C-1)',
    slug: 'pages-auth-onboarding--frame-02-step-games',
  },
  // DS-17 Phase C-1 sp6-7-nano cluster sample (#2166)
  {
    name: 'Game Night New Frame01 Step1 Quando (Phase C-1)',
    slug: 'pages-sp7-game-night-new--frame-01-step-1-quando',
  },
];

const ERROR_SUBSTRINGS = [
  'Could not find required',
  'No QueryClient set',
  'router mocks',
  'IntlProvider',
  // #5413: the crash of every story under next 16.4 with @storybook/nextjs 10.5.7
  // (`parentRenderTree` missing from the layout-router context mock).
  'Cannot read properties of undefined',
];

for (const { name, slug } of STORIES) {
  test(`Diagnostic: ${name} renders without provider errors`, async ({ page }) => {
    await page.goto(`/iframe.html?id=${slug}&viewMode=story`);
    // #5413: wait for an outcome Storybook commits, the story's DOM or its error
    // display, not for a fixed delay. `networkidle` does not count the fetch of
    // mockServiceWorker.js, which the MSW loader awaits before the story renders:
    // with that script slow (a loaded machine, a cold start) the root was still
    // empty after networkidle + 500 ms, and nothing named the cause.
    await page
      .waitForFunction(
        () =>
          document.body.classList.contains('sb-show-errordisplay') ||
          document.querySelector('#storybook-root > *') !== null,
        undefined,
        { timeout: 20_000 }
      )
      .catch(() => {
        // No outcome in time: the assertions below say which one is missing.
      });
    await page.waitForLoadState('networkidle');

    // #5413: the text first, so a red names the cause instead of «0 children».
    const bodyText = await page.locator('body').innerText();
    for (const needle of ERROR_SUBSTRINGS) {
      expect(bodyText, `${name} should not show "${needle}" error`).not.toContain(needle);
    }

    const rootChildren = await page.locator('#storybook-root > *').count();
    expect(rootChildren, `${name} should render content`).toBeGreaterThan(0);
  });
}
