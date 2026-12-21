import { test, expect, type Page } from '@playwright/test';

import { mockAuthEndpoints, mockLibraryHome, seedAuthSession } from './_helpers/seedAuthSession';
import { seedCookieConsent } from './_helpers/seedCookieConsent';

/**
 * Cascade drawer — ESC on an empty drawer stack is a no-op (Issue #1929, T2.4).
 *
 * It lived in `cross-asse-journey-1-dashboard-drawer-stack.spec.ts`, whose other three tests opened the
 * GameNight drawer from the Prossimi section of `/dashboard`. #5464 retired that page and the spec with it; this
 * test never needed the page — it reads `cascade-navigation-store` through the `window.__cascadeStoreForE2E`
 * bridge and the toast region — so it moved to `/library`, the home. The store is mounted for every
 * authenticated page (`SessionBanner` in the shell imports it), and the bridge is registered when the module
 * loads, so any authenticated page would do.
 *
 * `/library` asks `GET /api/v1/library/home` and nothing else, so the spec answers that with an empty list and
 * needs no backend: no seeding, no `cleanupTestEntities`.
 *
 * 🔴 It runs against `next dev` only. The bridge is compiled out under `NODE_ENV=production`, and the e2e
 * server is a production one (`next start`) when `CI === 'true'` or `FORCE_PRODUCTION_SERVER === 'true'`
 * (`playwright.config.ts`, `webServer.command`). There the page has no store to read, and the readout would
 * throw: a test that fails on every CI run for a reason that is not a defect. It skips instead, with the reason.
 * What it checks — the Escape key with nothing open — is covered nowhere else: `cascade-navigation-store.test.ts`
 * (Vitest) unit-tests `popDrawer`, not the gesture. Moving this to a unit test of the keyboard handler is the way
 * to have it run under `next start`.
 */
const PRODUCTION_SERVER =
  process.env.CI === 'true' || process.env.FORCE_PRODUCTION_SERVER === 'true';
test.describe('Cascade drawer — empty stack', () => {
  test.skip(({ browserName }) => browserName !== 'chromium', 'Chromium-only for speed');
  test.skip(
    PRODUCTION_SERVER,
    'LIMITE: il ponte window.__cascadeStoreForE2E non esiste in un build di produzione (CI e ' +
      'FORCE_PRODUCTION_SERVER usano `next start`, NODE_ENV=production): il test legge lo store, non il DOM. ' +
      'Gira con `next dev`; sotto `next start` il gesto «Esc senza drawer aperti» non ha altra copertura.'
  );

  test.beforeEach(async ({ page }) => {
    await seedCookieConsent(page);
    await seedAuthSession(page);
    await mockAuthEndpoints(page);
    await mockLibraryHome(page, []);
  });

  test('ESC on empty drawer stack is a no-op (no error toast, store unchanged)', async ({
    page,
  }) => {
    await page.goto('/library');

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

    // No error toast surfaced (functional: toast region empty)
    const toastRegion = page.locator('[role="status"][data-sonner-toaster]').first();
    const toastCount = await toastRegion.locator('[data-sonner-toast]').count();
    expect(toastCount).toBe(0);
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
