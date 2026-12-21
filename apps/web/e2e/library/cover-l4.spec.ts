/**
 * L4 PDF Cover Propagation — #1852
 *
 * Smoke test verifying the end-to-end cover-URL pipeline:
 *   PdfCoverR2Key (DB) → CoverUrlResolver → GET /api/v1/library/home projection
 *   → LibraryHomeGrid (coverUrl → imageUrl) → MeepleCard <img src>
 *
 * #5464 (stage 4 of #5297): `/library` is the home «I miei giochi» and reads ONE request,
 * `GET /api/v1/library/home`; the list it replaced (`GET /api/v1/library`, `{ items: [...] }`) is no longer read.
 *
 * Two tiers:
 *  1. cover-structural (always runs): mocks the library API with a populated
 *     coverUrl and asserts the card <img> renders with that exact URL.
 *     Proves the FE mapper does not silently discard the field.
 *
 *  2. cover-strict-r2 (#3498): the real-load, real-backend assertion now lives in
 *     apps/web/e2e/smoke-real-backend/cover-r2-strict.spec.ts (run by the
 *     e2e-cover-r2-strict job with MinIO + STORAGE_PROVIDER=s3). The old mocked
 *     `test.fixme` false-green was removed from this suite.
 */

import { test, expect } from '@playwright/test';

import { mockAuthEndpoints, mockLibraryHome, seedAuthSession } from '../_helpers/seedAuthSession';
import { seedCookieConsent } from '../_helpers/seedCookieConsent';

const COVER_URL = 'https://cdn.example.com/covers/catan-e2e-fixture.webp';
const PLACEHOLDER_PATTERN = /^data:/; // data-URI placeholder used when coverUrl is null

// A 1×1 PNG. `cdn.example.com` does not resolve (no network in CI, and it is a fixture host anyway): the browser's
// `onError` would flip the card to its emoji band and the <img> under test would disappear.
const ONE_PIXEL_PNG = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==',
  'base64'
);

const GAME_TITLE = 'Catan E2E Cover Test';

// A game of the home as the server sends it (`LibraryHomeGameSchema`); `coverUrl` is the field under test.
const HOME_GAME = {
  gameId: '00000000-0000-0000-0000-000000000002',
  isPrivate: false,
  title: GAME_TITLE,
  tint: 'Bosco',
  coverUrl: COVER_URL,
  minPlayers: 3,
  maxPlayers: 4,
  rulesReady: false,
  lastCompletedAt: null,
  inProgress: false,
};

test.describe('L4 PDF cover propagation (#1852)', () => {
  test.beforeEach(async ({ page }) => {
    // Session, cookie consent and the auth endpoints, as the a11y specs do (`e2e/a11y/library.spec.ts`). The legacy
    // `setupMockAuth` mocks `/auth/me` only: the shell then waits for `/auth/session/status` and `/library` stays
    // on «Verifica autorizzazioni…», so the home never renders (measured against the current app, #5464).
    await seedAuthSession(page);
    await seedCookieConsent(page);
    await mockAuthEndpoints(page);

    // Mock the home: one game with `coverUrl` populated. A context route on the exact `/api/v1/library/home` URL,
    // so it does not catch the other `/api/v1/library/*` reads.
    await mockLibraryHome(page, [HOME_GAME]);
    await page.route(COVER_URL, route =>
      route.fulfill({ status: 200, contentType: 'image/png', body: ONE_PIXEL_PNG })
    );
  });

  /**
   * Structural smoke — always runs, even in local dev with local storage.
   *
   * Verifies that when the API returns `coverUrl`, `LibraryHomeGrid`
   * (coverUrl → imageUrl) actually feeds it to MeepleCard, which renders
   * an <img> with that src.
   *
   * If this fails it means the mapper or the component silently discards
   * the coverUrl field — a regression in the L3/L4 plumbing regardless of
   * storage provider.
   */
  test('cover-structural: seeded coverUrl renders in card img src', async ({ page }) => {
    await page.goto('/library');
    await page.waitForLoadState('networkidle');

    // The card of our seeded game: one `Link` per game, named by the title.
    const gameCard = page.locator('[data-slot="library-grid-card"]', { hasText: GAME_TITLE });
    await expect(gameCard).toBeVisible({ timeout: 8000 });

    // The card MUST render the cover as an <img> whose src is the coverUrl we injected —
    // not a data: placeholder, and not the emoji band a cover-less card draws.
    const img = gameCard.locator('img').first();
    await expect(img, 'Expected the card to render the cover <img>').toHaveCount(1);
    const src = await img.getAttribute('src');
    expect(src, 'Expected card img src to be the injected coverUrl, not a placeholder').toBe(
      COVER_URL
    );
    expect(src, 'coverUrl must not be a data-URI placeholder').not.toMatch(PLACEHOLDER_PATTERN);
  });

  // Issue #3498: the mocked `cover-strict-r2` fixme (a false-green `src.match(/\.webp/)` over a
  // mocked coverUrl) is superseded by a REAL-LOAD assertion against a real backend + MinIO in
  // `apps/web/e2e/smoke-real-backend/cover-r2-strict.spec.ts` (run by the e2e-cover-r2-strict job).
  // Do NOT re-introduce a `test.fixme` cover-strict assertion here — `pnpm lint:no-cover-fixme` gates it.
});
