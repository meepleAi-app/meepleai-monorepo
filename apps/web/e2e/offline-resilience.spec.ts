/**
 * Offline resilience (#2054, #5403).
 *
 * Without the network the app says so: `OfflineIndicator`, mounted by `PWAProvider` in `app/providers.tsx`, shows
 * «You are offline» and «Changes will sync when connected», and hides itself when the network comes back. The page
 * already on screen stays usable: the library keeps its cards.
 *
 * The banner of #2054 (`ui/feedback/offline-banner.tsx`) was mounted by no page, and #5443 removed it. This spec looks
 * for the indicator the user sees, by its words: since #5443 they come from the catalogue, and the browser runs in
 * `en-US` (`playwright.config.ts`), so they are the English ones. #5443 also made it a live region and gave its words
 * one pair in every state: the last test measures it in the browser, in light and in dark.
 *
 * The backend is a fake in `page.route`: the user, the home of the library (`GET /api/v1/library/home`) with one game,
 * no live game, 404 for anything else.
 */

import { expect, test, type Page, type Route } from '@playwright/test';

import { hideNextDevIndicator } from './_helpers/hideNextDevIndicator';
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

type Theme = 'light' | 'dark';

/** The theme the page is born in: `localStorage.theme`, written before the first load. */
async function bornIn(page: Page, theme: Theme): Promise<void> {
  await page.addInitScript(value => {
    window.localStorage.setItem('theme', value);
  }, theme);
}

/**
 * WCAG contrast of the text of `element` against what is painted behind it. The browser converts the colours (a
 * canvas pixel: computed colours can be `lab()` or `oklch()`). The pixel is composed as the browser paints it, from
 * the root down: each ancestor's fill, and each ancestor's `opacity` applied to its whole group, so a translucent fill
 * or a faded line (`opacity-90`, a fade still running) counts. Measured twice, with the text and without.
 */
function contrastInPage(element: Element): number {
  const ctx = document.createElement('canvas').getContext('2d', { willReadFrequently: true });
  if (!ctx) throw new Error('no 2d canvas');
  type Rgba = [number, number, number, number];
  const rgba = (css: string): Rgba => {
    ctx.clearRect(0, 0, 1, 1);
    ctx.fillStyle = '#000';
    ctx.fillStyle = css;
    ctx.fillRect(0, 0, 1, 1);
    const d = ctx.getImageData(0, 0, 1, 1).data;
    return [d[0], d[1], d[2], d[3] / 255];
  };
  const over = (top: Rgba, bottom: Rgba): Rgba => {
    const a = top[3] + bottom[3] * (1 - top[3]);
    if (a === 0) return [0, 0, 0, 0];
    const c = [0, 1, 2].map(i => (top[i] * top[3] + bottom[i] * bottom[3] * (1 - top[3])) / a);
    return [c[0], c[1], c[2], a];
  };

  const chain: Element[] = [];
  for (let e: Element | null = element; e; e = e.parentElement) chain.push(e);
  // The group of each node, from the text up: its fill under what it contains, faded by its own opacity.
  const paint = (withText: boolean): Rgba => {
    let group: Rgba = withText ? rgba(getComputedStyle(element).color) : [0, 0, 0, 0];
    for (const node of chain) {
      const style = getComputedStyle(node);
      group = over(group, rgba(style.backgroundColor));
      group = [group[0], group[1], group[2], group[3] * Number(style.opacity)];
    }
    return over(group, [255, 255, 255, 1]);
  };

  const luminance = (c: Rgba) => {
    const [r, g, b] = c.slice(0, 3).map(v => {
      const s = v / 255;
      return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
    });
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  };
  const [hi, lo] = [luminance(paint(true)), luminance(paint(false))].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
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

  test('the notice is a live region, there before the network drops', async ({ page, context }) => {
    await openLibrary(page);
    // On the page and silent while the network is up: a region that appears together with its message is often
    // not announced.
    const region = page.locator('[data-slot="offline-indicator"]');
    await expect(region).toHaveAttribute('role', 'status');
    await expect(region).toBeEmpty();

    await context.setOffline(true);

    await expect(region).toContainText('You are offline');
    await expect(region).toContainText('Changes will sync when connected');
  });

  test('on the phone the notice leaves the bottom navigation free', async ({
    page,
    context,
  }, testInfo) => {
    test.skip(testInfo.project.name !== 'mobile-chrome', 'MobileBottomBar is md:hidden');
    // Under `next dev` its indicator sits over the «Giochi» tab: not the page's, and absent under `next start`.
    await hideNextDevIndicator(page);
    await openLibrary(page);
    await context.setOffline(true);
    await expect(page.getByText('You are offline', { exact: true })).toBeVisible();
    await page.waitForTimeout(1_000);

    // Each tab gets its own tap: what is painted on the centre of the tab is the tab, not the notice over it.
    const tabs = page.locator('[data-testid^="bottom-tab-"]');
    await expect(tabs).toHaveCount(3);
    const covered = await tabs.evaluateAll(all =>
      all
        .filter(tab => {
          const r = tab.getBoundingClientRect();
          const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
          return !hit || !tab.contains(hit);
        })
        .map(tab => tab.getAttribute('data-testid'))
    );
    expect(covered).toEqual([]);
  });

  for (const theme of ['light', 'dark'] as const) {
    test(`the notice reads at AA, ${theme}`, async ({ page, context }) => {
      await bornIn(page, theme);
      await openLibrary(page);
      await expect(page.locator('html')).toHaveAttribute('data-theme', theme);

      await context.setOffline(true);
      const title = page.getByText('You are offline', { exact: true });
      const detail = page.getByText('Changes will sync when connected', { exact: true });
      await expect(title).toBeVisible();
      // The notice enters with a 0.2 s fade: measured after it, not halfway.
      await page.waitForTimeout(1_000);

      const ratios = {
        title: await title.evaluate(contrastInPage),
        detail: await detail.evaluate(contrastInPage),
      };
      console.log(`offline notice, ${theme}: ${JSON.stringify(ratios)}`);
      expect(ratios.title, 'the title').toBeGreaterThanOrEqual(4.5);
      expect(ratios.detail, 'the second line').toBeGreaterThanOrEqual(4.5);
    });
  }
});
