/**
 * Accessibility tests — /library, la home «I miei giochi» (#5464, tappa 4 di #5297).
 *
 * Combines:
 *   - axe-core WCAG 2.1 AA scan sullo stato di default (la griglia popolata)
 *   - axe-core WCAG 2.1 AA scan sulla ricerca senza risultati (il messaggio e il
 *     link «Cercalo nel catalogo», che non ci sono nel default)
 *   - prefers-reduced-motion contract: AC §reduced-motion — verifica che la
 *     route `/library` rispetti l'override globale CSS (`globals.css:388-396`
 *     riduce `transition-duration` a 0.01ms !important sotto `@media
 *     (prefers-reduced-motion: reduce)`). Le card hover transitions su
 *     MeepleCard GridCard (default 350ms) devono collassare a sub-millisecondo.
 *
 * Il comportamento (filtri, ricerca, stati vuoto/errore/caricamento) è coperto a
 * livello unitario da `components/features/library-home/__tests__/LibraryHome.test.tsx`.
 * Questa suite verifica che il contratto regga contro la build di produzione.
 *
 * Auth bypass: `(authenticated)` route renders senza session perché
 * `(authenticated)/layout.tsx` non gate-keepa server-side e
 * `PLAYWRIGHT_AUTH_BYPASS=true` è settato dal webServer di playwright.config.ts.
 *
 * Dati: la home fa una sola richiesta, `GET /api/v1/library/home`, e la build di
 * produzione non ha il backend: la risposta è finta con `mockLibraryHome`. Non
 * c'è più `?fixture=` come nella hub che questa pagina ha sostituito.
 */
import AxeBuilder from '@axe-core/playwright';
import { test, expect, type Page } from '@playwright/test';

import { mockAuthEndpoints, mockLibraryHome, seedAuthSession } from '../_helpers/seedAuthSession';
import { seedCookieConsent } from '../_helpers/seedCookieConsent';

const WCAG_TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'];

async function gotoLibraryReady(page: Page): Promise<void> {
  await seedAuthSession(page);
  await seedCookieConsent(page);
  await mockAuthEndpoints(page);
  await mockLibraryHome(page, [
    { gameId: 'g-catan', isPrivate: false, title: 'Catan', minPlayers: 3, maxPlayers: 4 },
    {
      gameId: 'g-wingspan',
      isPrivate: false,
      title: 'Wingspan',
      tint: 'Bosco',
      minPlayers: 1,
      maxPlayers: 5,
      rulesReady: true,
      lastCompletedAt: '2026-12-02T20:00:00Z',
    },
    {
      gameId: 'g-private',
      isPrivate: true,
      title: 'Il mio prototipo',
      minPlayers: 2,
      maxPlayers: 2,
      inProgress: true,
    },
  ]);
  await page.goto('/library', { waitUntil: 'domcontentloaded' });
  await page.waitForSelector('[data-slot="library-home"]', { timeout: 30_000 });
  await expect(page.locator('[data-slot="library-grid-card"]').first()).toBeVisible();
}

test.describe('Library home — accessibility @a11y', () => {
  test('axe-core: no WCAG 2.1 AA violations on default state', async ({ page }) => {
    await gotoLibraryReady(page);

    const results = await new AxeBuilder({ page })
      .withTags(WCAG_TAGS)
      .exclude('#webpack-dev-server-client-overlay')
      .analyze();

    if (results.violations.length > 0) {
      const summary = results.violations
        .map(v => `[${v.impact}] ${v.id}: ${v.help} (${v.nodes.length} nodes)`)
        .join('\n');
      console.log('axe violations (default):\n' + summary);
    }
    expect(results.violations).toEqual([]);
  });

  test('axe-core: no WCAG 2.1 AA violations on search with no results', async ({ page }) => {
    await gotoLibraryReady(page);
    await page.getByRole('searchbox', { name: 'Cerca un gioco' }).fill('zzzqwerty');
    // #5487: by role, because a text match also finds the status sentence that starts with the same words.
    await expect(page.getByRole('heading', { name: 'Nessun gioco trovato' })).toBeVisible();

    const results = await new AxeBuilder({ page })
      .withTags(WCAG_TAGS)
      .exclude('#webpack-dev-server-client-overlay')
      .analyze();

    if (results.violations.length > 0) {
      const summary = results.violations
        .map(v => `[${v.impact}] ${v.id}: ${v.help} (${v.nodes.length} nodes)`)
        .join('\n');
      console.log('axe violations (no results):\n' + summary);
    }
    expect(results.violations).toEqual([]);
  });

  test('prefers-reduced-motion: card hover transitions collapse to sub-ms', async ({ page }) => {
    // Emulate reduced-motion BEFORE goto so the global CSS rule
    // (globals.css:388-396) applies on first paint. Without this the
    // GridCard `transition-all duration-[350ms]` runs full hover animation.
    await page.emulateMedia({ reducedMotion: 'reduce' });
    await gotoLibraryReady(page);

    // Inspect computed transition-duration on the GridCard element. Under
    // reduced motion the global override forces every element's
    // `transition-duration: 0.01ms !important`. The default GridCard CSS sets
    // 350ms; we expect <= 50ms to confirm the override.
    const transitionDurationMs = await page.evaluate(() => {
      const card = document.querySelector('[data-slot="library-grid-card"]') as HTMLElement | null;
      if (!card) return Number.POSITIVE_INFINITY;
      // GridCard internal element con transition lives below the data-slot
      // wrapper — inspect the deepest interactive child OR the wrapper itself.
      const inspectTarget = (card.querySelector('[class*="transition"]') as HTMLElement) ?? card;
      const cs = window.getComputedStyle(inspectTarget);
      // transition-duration may be a comma-separated list (e.g. "0.01s, 0.01s").
      // Take the max value.
      const durations = cs.transitionDuration.split(',').map(s => {
        const trimmed = s.trim();
        if (trimmed.endsWith('ms')) return parseFloat(trimmed);
        if (trimmed.endsWith('s')) return parseFloat(trimmed) * 1000;
        return parseFloat(trimmed) * 1000; // fallback: assume seconds
      });
      return Math.max(...durations);
    });

    expect(transitionDurationMs).toBeLessThanOrEqual(50);
  });
});
