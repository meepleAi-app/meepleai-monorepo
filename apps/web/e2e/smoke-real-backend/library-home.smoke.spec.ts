import { test, expect } from '@playwright/test';

import { smokeLogin, applySessionToPage } from './_helpers/auth';

test.describe('SMOKE — /library home «I miei giochi» (real backend)', () => {
  // The legacy `/games?tab=library` → `/library` redirect (PR #1567 / #1521) was
  // removed in the Asse D P2 refactor (2026-06-05): `/games` is now a multi-tab
  // hub orchestrator with Discover as the default tab. Hub coverage is owned by
  // `apps/web/e2e/asse-d-p2-games-discover-hub.spec.ts`.
  //
  // `/library` stopped being a multi-tab hub in #5464 (stage 4 of #5297): it is the
  // home of the user's games (catalog and private), fed by GET /api/v1/library/home.
  test('/library renders the games grid (or the empty state) — #5464', async ({
    page,
    request,
  }) => {
    const { cookieHeader } = await smokeLogin(request);
    await applySessionToPage(page, cookieHeader);
    await page.goto('/library', { waitUntil: 'domcontentloaded' });
    await page.waitForSelector('[data-slot="library-home"]', { timeout: 30_000 });
    await page.waitForSelector('[role="status"][aria-busy="true"]', {
      state: 'detached',
      timeout: 30_000,
    });
    await expect(page.getByRole('heading', { level: 1, name: 'I miei giochi' })).toBeVisible();
    // The smoke fixture user has 1 library entry → expect the grid; fall back to the
    // empty state if the fixture changes. Either proves the home branch mounted.
    await expect(
      page
        .locator('[data-slot="library-home-grid"]')
        .or(page.getByRole('heading', { name: 'La tua libreria è vuota' }))
    ).toBeVisible({ timeout: 30_000 });
    const errorState = await page.locator('[data-slot="library-home"] [role="alert"]').count();
    expect(errorState).toBe(0);
  });
});
