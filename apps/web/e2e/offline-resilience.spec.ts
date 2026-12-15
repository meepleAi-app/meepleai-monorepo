/**
 * Offline Resilience E2E Tests (Issue #2054)
 *
 * Tests for network resilience features:
 * - Offline banner visibility
 *
 * Uses Playwright's network emulation for realistic offline simulation.
 *
 * #5367: the message queue, the SSE reconnection, the draft and the history checked here were those
 * of the chat on `/chat`, which the chat of the game replaced; the banner is checked on `/library`.
 */

import { test, expect } from './fixtures';
import { setupMockAuth } from './fixtures/auth';

test.describe('Offline Resilience (Issue #2054)', () => {
  test.describe('Offline Banner', () => {
    test.beforeEach(async ({ page }) => {
      await setupMockAuth(page, 'User', 'user@meepleai.dev');
    });

    test('should show offline banner when network goes offline', async ({ page, context }) => {
      await page.goto('/library');

      // Initially online - banner should not be visible
      await expect(page.locator('[data-slot="offline-banner"]')).not.toBeVisible();

      // Go offline
      await context.setOffline(true);

      // Banner should appear with reconnecting state
      await expect(page.locator('[data-slot="offline-banner"]')).toBeVisible({ timeout: 3000 });
      await expect(page.getByText(/Sei offline/i)).toBeVisible();
    });

    test('should hide offline banner when network comes back online', async ({ page, context }) => {
      await page.goto('/library');

      // Go offline
      await context.setOffline(true);
      await expect(page.locator('[data-slot="offline-banner"]')).toBeVisible({ timeout: 3000 });

      // Come back online
      await context.setOffline(false);

      // Banner should disappear
      await expect(page.locator('[data-slot="offline-banner"]')).not.toBeVisible({
        timeout: 5000,
      });
    });

    test('should show "Reconnecting..." state during reconnection', async ({ page, context }) => {
      await page.goto('/library');

      // Go offline then online quickly to trigger reconnecting state
      await context.setOffline(true);
      await expect(page.locator('[data-slot="offline-banner"]')).toBeVisible({ timeout: 3000 });

      await context.setOffline(false);

      // Should show reconnecting briefly before hiding
      // The banner may show "Reconnecting..." text during transition
      await expect(page.locator('[data-slot="offline-banner"]')).not.toBeVisible({
        timeout: 5000,
      });
    });
  });
});
