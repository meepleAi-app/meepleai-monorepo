/**
 * E2E tests for the MobileBottomBar (mobile bottom tab bar).
 * Replaces the stale MobileTabBar/BottomNav specs after the sp4 navbar redesign.
 *
 * Component: apps/web/src/components/layout/AppNav/MobileBottomBar.tsx
 *  - data-testid="mobile-bottom-bar", aria-label="Navigazione principale"
 *  - three tabs since #5464 (Giochi, Serate, Tu): bottom-tab-{games,nights,me}
 *  - md:hidden (visible < 768px), fixed at the bottom, hidden on immersive routes.
 *
 * The bar mounts only for an authenticated session, so the spec seeds one (cookie + `GET /auth/me`) and
 * answers the two requests `/library` makes (`/library/home`, `/live-sessions/in-progress`) itself: it runs on
 * its own, with no backend. Until #5464 it went to `/library` with no session and skipped every test whose bar
 * was absent, which in an unauthenticated run was all of them. A missing bar is now a failure, not a skip.
 */
import { test, expect, type Route } from '@playwright/test';

import { hideNextDevIndicator } from './_helpers/hideNextDevIndicator';
import { mockAuthEndpoints, mockLibraryHome, seedAuthSession } from './_helpers/seedAuthSession';
import { seedCookieConsent } from './_helpers/seedCookieConsent';

// The service worker answers some requests itself and bypasses `page.route`.
test.use({ viewport: { width: 375, height: 667 }, serviceWorkers: 'block', locale: 'it-IT' }); // iPhone SE

const BAR = '[data-testid="mobile-bottom-bar"]';

test.beforeEach(async ({ page }) => {
  await seedCookieConsent(page);
  await seedAuthSession(page);
  // Any other `/api/v1/` request (the pages the tabs lead to) is answered with an empty 404: the spec asserts
  // on the bar and the URL, not on those pages. Registered first, so the specific routes below win over it.
  await page
    .context()
    .route(/\/api\/v1\//, (route: Route) =>
      route.fulfill({ status: 404, contentType: 'application/json', body: '{}' })
    );
  await mockAuthEndpoints(page);
  await mockLibraryHome(page, [
    { gameId: '00000000-0000-4000-8000-0000000000a1', isPrivate: false, title: 'Porto Ventoso' },
  ]);
  await page
    .context()
    .route(/\/api\/v1\/live-sessions\/in-progress(\?.*)?$/, (route: Route) =>
      route.fulfill({ status: 204 })
    );
  await hideNextDevIndicator(page);
});

test.describe('MobileBottomBar — mobile navigation (#5464)', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/library');
    // The server-rendered bar is visible before hydration, and React replaces it when it hydrates: a
    // `boundingBox()` taken in that window is null. The game card comes from the client-side fetch, so once
    // it is there the page has hydrated and the bar is the one the tests use.
    await expect(page.locator('[data-slot="library-grid-card"]')).toHaveCount(1);
    await expect(page.locator(BAR)).toBeVisible();
  });

  test('is visible on a mobile viewport', async ({ page }) => {
    await expect(page.locator(BAR)).toBeVisible();
  });

  test('renders the three sections: Giochi, Serate and Tu', async ({ page }) => {
    const bar = page.locator(BAR);
    await expect(page.getByTestId('bottom-tab-games')).toHaveText('Giochi');
    await expect(page.getByTestId('bottom-tab-nights')).toHaveText('Serate');
    await expect(page.getByTestId('bottom-tab-me')).toHaveText('Tu');
    await expect(bar.locator('a')).toHaveCount(3);
  });

  test('has no hamburger menu on the phone', async ({ page }) => {
    await expect(page.getByRole('button', { name: 'Menu navigazione' })).toHaveCount(0);
  });

  test('has the navigation aria-label', async ({ page }) => {
    await expect(page.locator(BAR)).toHaveAttribute('aria-label', 'Navigazione principale');
  });

  test('navigates to /game-nights from the Serate tab', async ({ page }) => {
    await page.getByTestId('bottom-tab-nights').click();
    await page.waitForURL(/\/game-nights/);
    expect(page.url()).toContain('/game-nights');
  });

  test('navigates to /me from the Tu tab, and marks it active', async ({ page }) => {
    await page.getByTestId('bottom-tab-me').click();
    await page.waitForURL(/\/me$/);
    await expect(page.getByTestId('bottom-tab-me')).toHaveAttribute('aria-current', 'page');
    await expect(page.getByTestId('bottom-tab-games')).not.toHaveAttribute('aria-current', 'page');
  });

  test('marks Giochi active on /library', async ({ page }) => {
    await expect(page.getByTestId('bottom-tab-games')).toHaveAttribute('aria-current', 'page');
  });

  test('has exactly one active tab', async ({ page }) => {
    const active = page.locator('[data-testid^="bottom-tab-"][aria-current="page"]');
    await expect(active).toHaveCount(1);
  });

  test('meets 44x44px touch targets (WCAG 2.1 AA)', async ({ page }) => {
    const tabs = page.locator(BAR).locator('a[data-testid^="bottom-tab-"]');
    await expect(tabs).toHaveCount(3);
    const count = await tabs.count();
    for (let i = 0; i < count; i++) {
      const box = await tabs.nth(i).boundingBox();
      expect(box).not.toBeNull();
      expect(box!.width).toBeGreaterThanOrEqual(44);
      expect(box!.height).toBeGreaterThanOrEqual(44);
    }
  });

  test('is anchored to the bottom of the viewport', async ({ page }) => {
    const box = await page.locator(BAR).boundingBox();
    expect(box).not.toBeNull();
    const vh = page.viewportSize()!.height;
    expect(box!.y + box!.height).toBeGreaterThanOrEqual(vh - 60);
  });
});

test.describe('MobileBottomBar — desktop visibility', () => {
  test('is hidden at 768px and above', async ({ page }) => {
    await page.setViewportSize({ width: 1024, height: 768 });
    await page.goto('/library');
    // The home has rendered (its heading), so «hidden» is the bar's state and not a page still loading.
    await expect(page.getByRole('heading', { name: 'I miei giochi' })).toBeVisible();
    await expect(page.locator(BAR)).toBeHidden();
  });
});
