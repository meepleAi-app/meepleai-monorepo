/**
 * ERR-14: Quota Exceeded Actions
 * Issue #3082 - P0 Critical
 *
 * Tests quota exceeded error handling:
 * - Session limit reached - cannot create session
 *
 * #5464: the «Library Quota», «Modal Interactions» and «Tier-specific Behavior» tests are gone. All four opened
 * `/library` and acted `if` a button named «add … library» was visible. At the merge-base of the stage
 * (`ab79487535`) that button existed — the «Add a new game to your library» CTA of `LibraryHeroDesktop`; the home
 * «I miei giochi» has a link «+ Aggiungi un gioco» instead, so the button is not on the page and the four passed
 * without exercising anything. The «5/5» readout and the «remove / manage library» button went in the same way
 * (earlier in this stage). The home shows no quota.
 *
 * What remains opens `/sessions`, which this stage did not touch, and is gated the same way (`if` the create
 * button is visible): kept as it was, not counted as coverage.
 */

import { test, expect } from '../fixtures';

import type { Page } from '@playwright/test';

const API_BASE =
  process.env.PLAYWRIGHT_API_BASE || process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';

interface QuotaStatus {
  library: { current: number; max: number; unlimited: boolean };
  sessions: { current: number; max: number; unlimited: boolean };
  pdf: { current: number; max: number; unlimited: boolean };
}

/**
 * Setup mock routes for quota exceeded testing
 */
async function setupQuotaExceededMocks(
  page: Page,
  options: {
    tier?: 'Free' | 'Normal' | 'Premium';
    libraryFull?: boolean;
    sessionsFull?: boolean;
    pdfFull?: boolean;
  } = {}
) {
  const { tier = 'Free', libraryFull = false, sessionsFull = false, pdfFull = false } = options;

  const quotaLimits = {
    Free: { library: 5, sessions: 3, pdf: 3 },
    Normal: { library: 50, sessions: 10, pdf: 20 },
    Premium: { library: 999, sessions: 999, pdf: 999 },
  };

  const limits = quotaLimits[tier];

  const quotaStatus: QuotaStatus = {
    library: {
      current: libraryFull ? limits.library : Math.floor(limits.library / 2),
      max: limits.library,
      unlimited: tier === 'Premium',
    },
    sessions: {
      current: sessionsFull ? limits.sessions : Math.floor(limits.sessions / 2),
      max: limits.sessions,
      unlimited: tier === 'Premium',
    },
    pdf: {
      current: pdfFull ? limits.pdf : Math.floor(limits.pdf / 2),
      max: limits.pdf,
      unlimited: tier === 'Premium',
    },
  };

  // Mock auth
  await page.route(`${API_BASE}/api/v1/auth/me`, async route => {
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        user: {
          id: 'test-user-id',
          email: 'test@example.com',
          displayName: 'Test User',
          role: 'User',
          tier,
        },
        expiresAt: new Date(Date.now() + 60 * 60 * 1000).toISOString(),
      }),
    });
  });

  // Mock quota status endpoint
  await page.route(`${API_BASE}/api/v1/users/me/quota`, async route => {
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(quotaStatus),
    });
  });

  // Mock library endpoint with quota enforcement
  await page.route(`${API_BASE}/api/v1/library**`, async route => {
    const method = route.request().method();

    if (method === 'GET') {
      const games = Array.from({ length: quotaStatus.library.current }, (_, i) => ({
        id: `game-${i + 1}`,
        title: `Library Game ${i + 1}`,
        addedAt: new Date().toISOString(),
      }));
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(games),
      });
    } else if (method === 'POST') {
      if (libraryFull && tier !== 'Premium') {
        await route.fulfill({
          status: 400,
          contentType: 'application/json',
          body: JSON.stringify({
            error: 'quota_exceeded',
            message: `Game library limit reached (${quotaStatus.library.max} games for ${tier} tier). Remove a game from your library to add another.`,
            quotaType: 'library',
            current: quotaStatus.library.current,
            max: quotaStatus.library.max,
            tier,
          }),
        });
      } else {
        await route.fulfill({
          status: 201,
          contentType: 'application/json',
          body: JSON.stringify({ id: 'new-game', title: 'New Game' }),
        });
      }
    } else if (method === 'DELETE') {
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({ message: 'Game removed from library' }),
      });
    } else {
      await route.continue();
    }
  });

  // Mock sessions endpoint with quota enforcement
  await page.route(`${API_BASE}/api/v1/sessions`, async route => {
    const method = route.request().method();

    if (method === 'GET') {
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify([]),
      });
    } else if (method === 'POST') {
      if (sessionsFull && tier !== 'Premium') {
        await route.fulfill({
          status: 400,
          contentType: 'application/json',
          body: JSON.stringify({
            error: 'quota_exceeded',
            message: `Session limit reached (${quotaStatus.sessions.max} active sessions for ${tier} tier). Close an active session to start a new one.`,
            quotaType: 'sessions',
            current: quotaStatus.sessions.current,
            max: quotaStatus.sessions.max,
            tier,
          }),
        });
      } else {
        await route.fulfill({
          status: 201,
          contentType: 'application/json',
          body: JSON.stringify({ id: 'new-session' }),
        });
      }
    } else {
      await route.continue();
    }
  });

  // Mock games catalog
  await page.route(`${API_BASE}/api/v1/games**`, async route => {
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify([
        { id: 'catalog-1', title: 'Chess', description: 'Classic game' },
        { id: 'catalog-2', title: 'Catan', description: 'Strategy game' },
        { id: 'catalog-3', title: 'Ticket to Ride', description: 'Railway game' },
      ]),
    });
  });

  // Mock PDF upload with quota enforcement
  await page.route(`${API_BASE}/api/v1/documents/upload`, async route => {
    if (pdfFull && tier !== 'Premium') {
      await route.fulfill({
        status: 403,
        contentType: 'application/json',
        body: JSON.stringify({
          error: 'Quota exceeded',
          message: `PDF upload limit reached (${quotaStatus.pdf.current}/${quotaStatus.pdf.max}).`,
          quotaType: 'pdf',
        }),
      });
    } else {
      await route.fulfill({
        status: 201,
        contentType: 'application/json',
        body: JSON.stringify({ id: 'new-pdf', status: 'processing' }),
      });
    }
  });

  return { quotaStatus, limits, tier };
}

test.describe('ERR-14: Quota Exceeded Actions', () => {
  test.describe('Session Quota', () => {
    test('should show quota exceeded when session limit reached', async ({ page }) => {
      await setupQuotaExceededMocks(page, {
        tier: 'Free',
        sessionsFull: true,
      });

      await page.goto('/sessions');
      await page.waitForLoadState('networkidle');

      // Try to create session
      const createButton = page.getByRole('button', {
        name: /create.*session|new.*session|start/i,
      });

      if (await createButton.isVisible()) {
        await createButton.click();

        // Should show quota exceeded message
        await expect(
          page.getByText(/limit.*reached|quota.*exceeded|cannot.*create/i)
        ).toBeVisible();
      }
    });

    test('should suggest ending existing session', async ({ page }) => {
      await setupQuotaExceededMocks(page, {
        tier: 'Free',
        sessionsFull: true,
      });

      await page.goto('/sessions');
      await page.waitForLoadState('networkidle');

      const createButton = page.getByRole('button', { name: /create.*session/i });

      if (await createButton.isVisible()) {
        await createButton.click();

        // Should suggest ending existing sessions
        await expect(
          page
            .getByText(/end.*session|close.*session|manage.*session/i)
            .or(page.getByRole('button', { name: /end|close/i }))
        ).toBeVisible();
      }
    });
  });
});
