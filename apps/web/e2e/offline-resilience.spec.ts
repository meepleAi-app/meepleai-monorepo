/**
 * Offline resilience (#2054, #5403).
 *
 * Without the network the app says so: `OfflineIndicator`, mounted by `PWAProvider` in `app/providers.tsx`, shows
 * «You are offline» and «Changes will sync when connected», and hides itself when the network comes back. The page
 * already on screen stays usable: the library keeps its cards.
 *
 * The banner of #2054 (`ui/feedback/offline-banner.tsx`, «Sei offline») is not mounted by any page: the specs that
 * looked for its `data-slot` were red. This one looks for the indicator the user sees, by its text, which is English
 * whatever the language of the interface (#5403). If `OfflineIndicator` moves to the catalogue, this spec changes in
 * the same PR.
 *
 * The backend is a fake in `page.route`: the user, the home of the library (`GET /api/v1/library/home`) with one game,
 * no live game, 404 for anything else.
 */

import { expect, test, type Page, type Route } from '@playwright/test';

import {
  libraryHomeBody,
  seedAuthSession,
  type LibraryHomeFixtureGame,
} from './_helpers/seedAuthSession';
import { seedCookieConsent } from './_helpers/seedCookieConsent';

test.use({ serviceWorkers: 'block' });

const USER_ID = '5a4b3c2d-1e0f-4a9b-8c7d-6e5f4a3b2c1d';

/** The one game of the library, as `GET /api/v1/library/home` returns it. */
const CHESS: LibraryHomeFixtureGame = {
  gameId: '7c6d5e4f-3a2b-4c1d-8e9f-0a1b2c3d4e5f',
  isPrivate: false,
  title: 'Chess',
  tint: 'Bosco',
  minPlayers: 2,
  maxPlayers: 2,
};

async function serve(route: Route): Promise<void> {
  const request = route.request();
  const path = new URL(request.url()).pathname;
  const json = (status: number, payload: unknown) =>
    route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(payload) });

  if (request.method() === 'GET' && path === '/api/v1/auth/me') {
    return json(200, {
      user: {
        id: USER_ID,
        email: 'giulia@meepleai.dev',
        displayName: 'Giulia',
        role: 'User',
        onboardingCompleted: true,
        onboardingSkipped: false,
        emailVerified: true,
      },
      expiresAt: '2099-01-01T00:00:00Z',
    });
  }
  if (request.method() === 'GET' && path === '/api/v1/library/home') {
    return json(200, libraryHomeBody([CHESS]));
  }
  // No game in progress: the bar of the live game polls this on every page.
  if (request.method() === 'GET' && path === '/api/v1/live-sessions/in-progress') {
    return route.fulfill({ status: 204 });
  }
  return json(404, { error: 'not_found' });
}

async function install(page: Page): Promise<void> {
  // The consent banner covers the bottom of every page: answered before the first load.
  await seedCookieConsent(page);
  await seedAuthSession(page);
  await page.route('**/hubs/**', route => route.abort('failed'));
  await page.route('**/api/v1/**', serve);
}

/** The library, loaded, with the card of Chess. */
async function openLibrary(page: Page) {
  await install(page);
  await page.goto('/library');
  const card = page.locator('[data-slot="library-grid-card"]', { hasText: 'Chess' });
  await expect(card).toBeVisible();
  return card;
}

test.describe('Offline resilience (#2054, #5403)', () => {
  test('without the network the app says so, and that changes will sync', async ({
    page,
    context,
  }) => {
    await openLibrary(page);
    await expect(page.getByText('You are offline')).toHaveCount(0);

    await context.setOffline(true);

    await expect(page.getByText('You are offline')).toBeVisible();
    await expect(page.getByText('Changes will sync when connected')).toBeVisible();
  });

  test('when the network comes back the notice goes away', async ({ page, context }) => {
    await openLibrary(page);
    await context.setOffline(true);
    await expect(page.getByText('You are offline')).toBeVisible();

    await context.setOffline(false);

    await expect(page.getByText('You are offline')).toHaveCount(0, { timeout: 5_000 });
  });

  test('offline, the library already on screen keeps its cards', async ({ page, context }) => {
    const card = await openLibrary(page);

    await context.setOffline(true);
    await expect(page.getByText('You are offline')).toBeVisible();

    await expect(card).toBeVisible();
  });
});
