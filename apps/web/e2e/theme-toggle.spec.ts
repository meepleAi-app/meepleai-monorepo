/**
 * E2E Test: Theme Toggle Functionality - Issue #2965 Wave 9
 *
 * Verifies dual-theme system works correctly across the application.
 *
 * Tests:
 * - Theme toggle button visibility
 * - Theme switching (light ↔ dark)
 * - localStorage persistence
 * - Visual verification (class changes)
 * - No layout shifts
 */

import { test, expect, type Page } from '@playwright/test';

import {
  hasRealAdminCredentials,
  loginAsRealAdmin,
  MISSING_CREDENTIALS_REASON,
} from './_helpers/realAdminAuth';
import { getTextMatcher } from './fixtures/i18n';

// The «Tema» row of the avatar menu is a menu item, not a button (#5464): a button nested in a menu item is invalid, and
// Radix keeps Tab and the arrow keys on the items. Its name is the action («Attiva tema scuro»); its visible value
// (`theme-menu-value`) is the theme as it is NOW, from `navigation.me.themeLight` / `themeDark` like the row of /me.
// The labels are matched in any language: the project's browser locale is `en-US`.
const themeMenuItem = (page: Page) => page.getByRole('menuitem', { name: /tema|theme/i });
const themeValue = (page: Page) => page.getByTestId('theme-menu-value');
const LIGHT_LABEL = getTextMatcher('navigation.me.themeLight');
const DARK_LABEL = getTextMatcher('navigation.me.themeDark');

test.describe('Theme Toggle - Dual-Theme System', () => {
  test.beforeEach(async ({ page }) => {
    // #4106: questa spec non autenticava. La rotta e' protetta, quindi ogni asserzione
    // cadeva sulla pagina di login e il sintomo (`toBeVisible` che non trova nulla) somigliava
    // a una deriva di selettori. Causa stabilita guardando l'istantanea di pagina, non il
    // messaggio d'errore.
    test.skip(!hasRealAdminCredentials, MISSING_CREDENTIALS_REASON);
    await loginAsRealAdmin(page);

    // Start on dashboard (requires auth - adjust if needed)
    await page.goto('/library');

    // Wait for page load
    await page.waitForLoadState('networkidle');
  });

  test('should show ThemeToggle in TopNav user dropdown', async ({ page }) => {
    // Click user avatar in TopNav
    const userAvatar = page.getByRole('button', { name: /avatar|profilo|user/i }).first();
    await expect(userAvatar).toBeVisible();
    await userAvatar.click();

    // Verify dropdown opens
    const dropdown = page.getByRole('menu').or(page.locator('[role="menu"]'));
    await expect(dropdown).toBeVisible();

    // Verify the theme row exists: a menu item since #5464, not a button
    await expect(themeMenuItem(page)).toBeVisible();
  });

  test('should toggle theme from light to dark', async ({ page }) => {
    // Get initial theme (should be light by default)
    const htmlElement = page.locator('html');
    const initialClass = await htmlElement.getAttribute('class');

    // Open user dropdown
    const userAvatar = page.getByRole('button', { name: /avatar|profilo|user/i }).first();
    await userAvatar.click();

    // Click theme toggle
    await themeMenuItem(page).click();

    // Wait for theme change
    await page.waitForTimeout(300); // Transition duration

    // Verify theme class changed
    const newClass = await htmlElement.getAttribute('class');
    expect(newClass).not.toBe(initialClass);

    // Should now have 'dark' class (or not have it, depending on initial state)
    if (initialClass?.includes('dark')) {
      expect(newClass).not.toContain('dark');
    } else {
      expect(newClass).toContain('dark');
    }
  });

  test('should persist theme preference in localStorage', async ({ page, context }) => {
    // Open user dropdown and toggle theme
    const userAvatar = page.getByRole('button', { name: /avatar|profilo|user/i }).first();
    await userAvatar.click();

    await themeMenuItem(page).click();

    // Get current theme from localStorage
    const theme = await page.evaluate(() => localStorage.getItem('theme'));
    expect(theme).toBeTruthy();

    // Reload page
    await page.reload();
    await page.waitForLoadState('networkidle');

    // Verify theme persisted
    const persistedTheme = await page.evaluate(() => localStorage.getItem('theme'));
    expect(persistedTheme).toBe(theme);

    // Verify HTML class matches persisted theme
    const htmlClass = await page.locator('html').getAttribute('class');
    if (theme === 'dark') {
      expect(htmlClass).toContain('dark');
    }
  });

  test('should show glass effects in light mode (desktop)', async ({ page }) => {
    // Ensure light mode
    await page.evaluate(() => {
      localStorage.setItem('theme', 'light');
      document.documentElement.classList.remove('dark');
    });
    await page.reload();

    // Check for backdrop-blur in computed styles (desktop only)
    const card = page.locator('[class*="backdrop-blur"]').first();

    // On desktop (viewport ≥768px), blur should be present
    const computedStyle = await card.evaluate(el => {
      const style = window.getComputedStyle(el);
      return style.backdropFilter || style.webkitBackdropFilter;
    });

    // Expect some blur value (blur(8px), blur(12px), etc.)
    expect(computedStyle).toMatch(/blur\(/);
  });

  test('in tema scuro il fondo della pagina usa il token scuro', async ({ page }) => {
    // #4106: la versione precedente cercava `locator('[class*="dark:bg-card"]')`. Quel
    // selettore asserisce un MECCANISMO, non un comportamento — e il meccanismo e' stato
    // sostituito: il design system e' passato ai token semantici (`bg-card` risolve per tema
    // via variabili CSS sotto `[data-theme]`), quindi le varianti `dark:` non servono piu'.
    // `grep -rl "dark:bg-card" src` le trova solo in `(auth)/welcome` e in uno step del
    // wizard admin: su `/dashboard` non ce n'e' nessuna, e il test andava in timeout.
    //
    // Qui si verifica il contratto vero: cambiando tema, il colore **calcolato** del fondo
    // cambia. Non dipende da quali classi lo producano.
    await page.evaluate(() => {
      localStorage.setItem('theme', 'light');
    });
    await page.reload();
    await page.waitForLoadState('networkidle');
    const lightBg = await page.locator('body').evaluate(el => getComputedStyle(el).backgroundColor);

    await page.evaluate(() => {
      localStorage.setItem('theme', 'dark');
    });
    await page.reload();
    await page.waitForLoadState('networkidle');

    await expect(page.locator('html')).toHaveClass(/dark/);
    const darkBg = await page.locator('body').evaluate(el => getComputedStyle(el).backgroundColor);

    // Il confronto fra i due e' l'asserzione: un valore atteso cablato (`rgb(...)`) sarebbe
    // una soglia che invecchia a ogni ritocco della palette.
    expect(darkBg).not.toBe(lightBg);
    expect(darkBg).not.toBe('rgba(0, 0, 0, 0)');
  });

  test('should not cause layout shifts when switching themes', async ({ page }) => {
    // Get initial layout metrics
    const initialHeight = await page.evaluate(() => document.body.scrollHeight);

    // Toggle theme
    const userAvatar = page.getByRole('button', { name: /avatar|profilo|user/i }).first();
    await userAvatar.click();
    await themeMenuItem(page).click();

    // Wait for transition
    await page.waitForTimeout(500);

    // Check layout didn't shift significantly
    const newHeight = await page.evaluate(() => document.body.scrollHeight);
    const shift = Math.abs(newHeight - initialHeight);

    // Allow small shift (<5px for rounding), but not major layout changes
    expect(shift).toBeLessThan(5);
  });

  test('should work on mobile viewport', async ({ page }) => {
    // Set mobile viewport
    await page.setViewportSize({ width: 375, height: 667 }); // iPhone SE

    await page.goto('/library');
    await page.waitForLoadState('networkidle');

    // Mobile uses BottomNav, not TopNav
    // ThemeToggle might be in settings or mobile menu
    // For now, verify page renders without errors
    await expect(page.locator('body')).toBeVisible();

    // Verify theme can be set programmatically
    await page.evaluate(() => {
      localStorage.setItem('theme', 'dark');
      document.documentElement.classList.add('dark');
    });
    await page.reload();

    const htmlClass = await page.locator('html').getAttribute('class');
    expect(htmlClass).toContain('dark');
  });

  test('the «Tema» row of the avatar menu shows the current theme, and a click switches it', async ({
    page,
  }) => {
    // Set light mode
    await page.evaluate(() => {
      localStorage.setItem('theme', 'light');
      document.documentElement.classList.remove('dark');
    });
    await page.reload();

    // Open dropdown
    const userAvatar = page.getByRole('button', { name: /avatar|profilo|user/i }).first();
    await userAvatar.click();

    // In light mode the row says the theme IS light (not the one it switches to), as /me does (#5464, ruling 20):
    // «Scuro» next to «Tema» in a light theme read as «the theme is dark».
    await expect(themeValue(page)).toHaveText(LIGHT_LABEL);
    await expect(themeValue(page)).not.toHaveText(DARK_LABEL);

    // A click switches the theme, the menu stays open, and the row follows: now it says the dark one.
    await themeMenuItem(page).click();
    await expect(page.locator('html')).toHaveClass(/dark/);
    await expect(page.getByRole('menu')).toBeVisible();
    await expect(themeValue(page)).toHaveText(DARK_LABEL);
    await expect(themeValue(page)).not.toHaveText(LIGHT_LABEL);
  });
});
