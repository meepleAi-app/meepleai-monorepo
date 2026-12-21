/**
 * SMOKE — /games/[id] real backend (authenticated route, Wave C.1, Issue #581).
 *
 * Tests the frontend route against the real backend in nightly smoke workflow.
 * No visual baselines — functional shell assertion only.
 *
 * Strategy:
 *   - Deterministic UUID `NEVER_EXISTS_ID` always drives the not-found shell,
 *     confirming the frontend renders gracefully without a real game.
 *   - If `SMOKE_GAME_DETAIL_ID` env var is set (seeded staging game), navigate
 *     to that real id with `?vista=catalogo` and assert the default render shell
 *     appears. Without it a game in the user's library leaves for its game page,
 *     `/library/{id}` (#5315).
 *
 * Auth (#960 → Smoke RCA-2): the `(authenticated)` layout requires a session
 * cookie. Even with `PLAYWRIGHT_AUTH_BYPASS=true` the `proxy.ts:386` bypass
 * branch is only taken when `sessionCookieValue` is present. We MUST
 * `smokeLogin` + `applySessionToPage` before navigation.
 *
 * data-slot selectors match committed Task 3 orchestrator shells:
 *   - default: `[data-slot="game-detail-view"]`
 *   - not-found: `[data-slot="game-detail-not-found"]`
 *
 * Dispatched manually post-merge via:
 *   `gh workflow run smoke.yml --ref main-dev -f SMOKE_GAME_DETAIL_ID=<uuid>`
 */
import { test, expect } from '@playwright/test';

import { applySessionToPage, smokeLogin } from './_helpers/auth';

/**
 * Deterministic UUID that NEVER exists in any environment — drives the
 * frontend not-found shell without needing a seeded game.
 * Same UUID used by the visual fixture sentinel to avoid accidental real-API
 * calls in visual-test builds.
 */
const NEVER_EXISTS_ID = '00000000-0000-4000-8000-000000000581' as const;

test.describe('SMOKE — /games/[id] real backend', () => {
  test.beforeEach(async ({ page, request }) => {
    const { cookieHeaders } = await smokeLogin(request);
    await applySessionToPage(page, cookieHeaders);
  });

  test('frontend /games/{id} renders not-found shell for deterministic UUID', async ({ page }) => {
    // NEVER_EXISTS_ID ensures the backend returns 404 → frontend renders not-found shell.
    // Validates the FSM Cell 4 path (detail success(null)) against real backend.
    await page.goto(`/games/${NEVER_EXISTS_ID}`, { waitUntil: 'domcontentloaded' });
    await page.waitForSelector('[data-slot="game-detail-not-found"]', { timeout: 30_000 });
    await expect(page.locator('[data-slot="game-detail-not-found-cta"]')).toBeVisible();
  });

  test('frontend /games/{id} renders default or not-found shell for seeded id', async ({
    page,
  }) => {
    // If SMOKE_GAME_DETAIL_ID is set, navigate to a real seeded game id and
    // assert that EITHER the default render shell (a catalog game, in the user's
    // library or not) OR the not-found shell (an id no catalog has) renders.
    // #5315: `/games/{id}` sends a game in the user's library to its game page,
    // `/library/{id}`, which has neither shell; `?vista=catalogo` («Vedi nel
    // catalogo ›» of the game page) keeps the catalog page for it.
    // Falls back to NEVER_EXISTS_ID when env is unset (CI without seeded data).
    const targetId = process.env.SMOKE_GAME_DETAIL_ID ?? NEVER_EXISTS_ID;

    await page.goto(`/games/${targetId}?vista=catalogo`, { waitUntil: 'domcontentloaded' });
    await page.waitForSelector(
      '[data-slot="game-detail-view"], [data-slot="game-detail-not-found"]',
      { timeout: 30_000 }
    );
  });
});
