import { test, expect, type Page } from '@playwright/test';

import { mockAuthEndpoints, mockLibraryHome, seedAuthSession } from './_helpers/seedAuthSession';
import { seedCookieConsent } from './_helpers/seedCookieConsent';

/**
 * Cascade drawer — ESC on an empty drawer stack is a no-op (Issue #1929, T2.4).
 *
 * It lived in `cross-asse-journey-1-dashboard-drawer-stack.spec.ts`, whose other three tests opened the
 * GameNight drawer from the Prossimi section of `/dashboard`. #5464 retired that page and the spec with it; this
 * test never needed the page — it reads `cascade-navigation-store` through the `window.__cascadeStoreForE2E`
 * bridge and the DOM — so it moved to `/library`, the home. The store is mounted for every
 * authenticated page (`SessionBanner` in the shell imports it), and the bridge is registered when the module
 * loads, so any authenticated page would do.
 *
 * `/library` asks `GET /api/v1/library/home` and nothing else, so the spec answers that with an empty list and
 * needs no backend: no seeding, no `cleanupTestEntities`.
 *
 * Two tests, because they need different things. «No error toast after Escape» reads the DOM and runs on any
 * server. «Store unchanged» reads `cascade-navigation-store` through the bridge, and 🔴 the bridge is compiled out
 * under `NODE_ENV=production`: the e2e server is a production one (`next start`) when `CI === 'true'` or
 * `FORCE_PRODUCTION_SERVER === 'true'` (`playwright.config.ts`, `webServer.command`). There the page has no store
 * to read and the readout would throw — a test that fails on every CI run for a reason that is not a defect — so
 * only that one skips, with the reason. What it checks — the Escape key with nothing open — is covered nowhere
 * else: `cascade-navigation-store.test.ts` (Vitest) unit-tests `popDrawer`, not the gesture. Moving it to a unit
 * test of the keyboard handler is the way to have it run under `next start`.
 */
const PRODUCTION_SERVER =
  process.env.CI === 'true' || process.env.FORCE_PRODUCTION_SERVER === 'true';

test.describe('Cascade drawer — empty stack', () => {
  test.skip(({ browserName }) => browserName !== 'chromium', 'Chromium-only for speed');

  test.beforeEach(async ({ page }) => {
    await seedCookieConsent(page);
    await seedAuthSession(page);
    await mockAuthEndpoints(page);
    await mockLibraryHome(page, []);
  });

  test('ESC on empty drawer stack raises no error toast', async ({ page }) => {
    await page.goto('/library');
    // The empty state comes from `GET /api/v1/library/home`, which only a hydrated page asks: Escape
    // is pressed on a live page, not on the server-rendered one.
    await expect(page.getByRole('heading', { name: 'La tua libreria è vuota' })).toBeVisible();

    // ESC pressed with no drawer open
    await page.keyboard.press('Escape');

    // No error toast surfaced. Every sonner toast is a `[data-sonner-toast]`, wherever its region is.
    await expect(page.locator('[data-sonner-toast]')).toHaveCount(0);
    // And the page is still the home: the gesture did not navigate or crash it.
    await expect(page).toHaveURL(/\/library$/);
    await expect(page.getByRole('heading', { name: 'La tua libreria è vuota' })).toBeVisible();
  });

  test.describe('store, through the bridge', () => {
    test.skip(
      PRODUCTION_SERVER,
      'LIMITE: il ponte window.__cascadeStoreForE2E non esiste in un build di produzione (CI e ' +
        'FORCE_PRODUCTION_SERVER usano `next start`, NODE_ENV=production): il test legge lo store, non il DOM. ' +
        'Gira con `next dev`; sotto `next start` il gesto «Esc senza drawer aperti» non ha altra copertura.'
    );

    test('ESC on empty drawer stack leaves the store unchanged', async ({ page }) => {
      await page.goto('/library');
      await expect(page.getByRole('heading', { name: 'La tua libreria è vuota' })).toBeVisible();

      // Verify initial state is closed (no drawers open)
      const storeBefore = await readCascadeStore(page);
      expect(storeBefore.state).toBe('closed');

      // ESC pressed with no drawer open
      await page.keyboard.press('Escape');

      // Store unchanged — no popDrawer attempted, no crash
      const storeAfter = await readCascadeStore(page);
      expect(storeAfter.state).toBe('closed');
      expect(storeAfter.activeEntityType).toBe(null);
      expect(storeAfter.activeEntityId).toBe(null);
      expect(storeAfter.drawerStack).toHaveLength(0);
    });
  });
});

/**
 * Reads the cascade-navigation-store state via the `window.__cascadeStoreForE2E` bridge
 * (`cascade-navigation-store.ts`, registered outside production builds).
 *
 * If the bridge is missing, throws with a clear diagnostic. Do NOT fall back to DOM heuristics — the assertion
 * is about the store, and a DOM guess would pass for the wrong reason.
 */
async function readCascadeStore(page: Page): Promise<{
  state: string;
  activeEntityType: string | null;
  activeEntityId: string | null;
  drawerStack: Array<{ entityType: string; entityId: string }>;
}> {
  // The store lives in a chunk the shell loads after hydration, and the bridge is registered when that module
  // evaluates: a readout right after `goto` (which waits for `load`) found nothing in the first half second.
  await page
    .waitForFunction(() => '__cascadeStoreForE2E' in window, undefined, { timeout: 15_000 })
    .catch(() => undefined); // the diagnostic below says what is missing, with the build to blame
  return await page.evaluate(() => {
    const store = (
      window as unknown as {
        __cascadeStoreForE2E?: {
          getState: () => {
            state: string;
            activeEntityType: string | null;
            activeEntityId: string | null;
            drawerStack: Array<{ entityType: string; entityId: string }>;
          };
        };
      }
    ).__cascadeStoreForE2E;

    if (!store) {
      throw new Error(
        'cascade-navigation-store not exposed as window.__cascadeStoreForE2E. ' +
          'Verify the bridge is registered in `src/lib/stores/cascade-navigation-store.ts` ' +
          'and that NODE_ENV !== "production" in this build.'
      );
    }

    return store.getState();
  });
}
