/**
 * Accessibility tests — la home e la navigazione (#5464, tappa 4 di #5297, compito 12).
 *
 * Una scansione axe WCAG 2.1 AA per ogni stato che la tappa ha disegnato (mockup approvato
 * `admin-mockups/design_files/page-library-home-and-nav.html`), contro il finto backend della chat del gioco
 * (`FakeGameChatBackend`, `_helpers/fakeGameChatBackend.ts`), in chiaro e in scuro, a 390×844 (le tre schede in basso) e a
 * 1280×860 (la barra in alto):
 *   - `/library`, «I miei giochi», senza una partita in corso;
 *   - `/library` con la barra «Partita in corso» sopra la griglia;
 *   - `/me`, «Tu».
 *
 * Ogni prova fissa la sua misura prima di navigare, come gli altri spec axe (`game-chat.spec.ts`,
 * `session-live.spec.ts`): così non dipende dal progetto che la esegue.
 *
 * Un fallimento axe è una regressione vera del componente: si corregge lì, non qui. Nessuna esclusione, nessun test
 * saltato per farlo passare.
 *
 * Il tema: `localStorage.theme` si scrive prima della navigazione, così la pagina nasce già nel tema giusto; `defaultTheme`
 * è "light" con `enableSystem`, e il solo `colorScheme` del browser non lo cambierebbe. Axe parte quando `<html>` ha
 * `data-theme` del tema voluto, mai su una pagina a metà fra i due.
 *
 * Il finto backend ha le trappole di ogni spec con un backend finto (testata di `fakeGameChatBackend.ts`): il service
 * worker si blocca (`serviceWorkers: 'block'`), e il controllo che ogni richiesta abbia avuto una risposta sta nello
 * smontaggio del fixture, non in un `afterEach`. Le etichette della navigazione sono chiavi i18n: la lingua del browser è
 * `it-IT`, perché quella di `playwright.config.ts` è `en-US`.
 *
 * Gira con `pnpm test:a11y:e2e` (progetto `desktop-chrome`, `scripts/run-a11y-e2e.mjs`).
 */
import AxeBuilder from '@axe-core/playwright';
import { expect, type Page } from '@playwright/test';

import { chatBackendTest as test, expectSettled } from '../_helpers/gameChatSpecKit';

const WCAG_TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'];

const SCREENS = [
  // La resa del telefono: le tre schede in basso (progetto `mobile-chrome`, e il disegno della tappa).
  { name: 'telefono', size: { width: 390, height: 844 } },
  // La misura del disegno da desktop: la barra in alto con le tre sezioni.
  { name: 'desktop', size: { width: 1280, height: 860 } },
] as const;

const THEMES = ['light', 'dark'] as const;

type Theme = (typeof THEMES)[number];

test.use({ serviceWorkers: 'block', locale: 'it-IT' });

/** Il tema della pagina, scritto prima della navigazione: le pagine che si aprono dopo nascono già in quel tema. */
async function useTheme(page: Page, theme: Theme): Promise<void> {
  await page.addInitScript(value => {
    try {
      window.localStorage.setItem('theme', value);
    } catch {
      // Storage not available: the page keeps its default theme, and the check below says so.
    }
  }, theme);
}

/**
 * Axe sulla pagina com'è ora, nel `theme` che deve avere. Prima aspetta che `<html>` abbia `data-theme` di quel tema, e
 * che nessun elemento sia ancora occupato (`aria-busy`): una pagina che si carica non è lo stato da misurare.
 */
async function expectNoViolations(page: Page, theme: Theme, label: string): Promise<void> {
  await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
  await expect(page.locator('[aria-busy="true"]')).toHaveCount(0);

  const results = await new AxeBuilder({ page })
    .withTags(WCAG_TAGS)
    .exclude('#webpack-dev-server-client-overlay')
    .analyze();

  if (results.violations.length > 0) {
    const summary = results.violations
      .map(v => {
        const nodes = v.nodes.map(node => `    ${node.target.join(' ')}`).join('\n');
        return `[${v.impact}] ${v.id}: ${v.help} (${v.nodes.length} nodes)\n${nodes}`;
      })
      .join('\n');
    console.log(`axe violations (${label}, ${theme}):\n${summary}`);
  }
  expect(results.violations).toEqual([]);
}

const liveBar = (page: Page) => page.getByRole('complementary', { name: 'Partita in corso' });

test.describe('La home e la navigazione — accessibility @a11y', () => {
  for (const screen of SCREENS) {
    for (const theme of THEMES) {
      test(`/library senza una partita in corso, ${screen.name}, ${theme}: nessuna violazione AA`, async ({
        page,
        chatBackend,
      }) => {
        await page.setViewportSize(screen.size);
        const backend = await chatBackend();
        await useTheme(page, theme);
        await page.goto('/library');
        await expect(page.getByRole('heading', { level: 1, name: 'I miei giochi' })).toBeVisible();
        await expect(page.locator('[data-slot="library-grid-card"]')).toHaveCount(2);
        // La barra non c'è perché la partita non c'è, non perché la pagina non ha ancora chiesto.
        await expectSettled(backend);
        await expect(liveBar(page)).toHaveCount(0);

        await expectNoViolations(page, theme, `/library, ${screen.name}`);
      });

      test(`/library con la barra «Partita in corso», ${screen.name}, ${theme}: nessuna violazione AA`, async ({
        page,
        chatBackend,
      }) => {
        await page.setViewportSize(screen.size);
        await chatBackend({ currentSession: 'playing' });
        await useTheme(page, theme);
        await page.goto('/library');
        await expect(page.getByRole('heading', { level: 1, name: 'I miei giochi' })).toBeVisible();
        await expect(page.locator('[data-slot="library-grid-card"]')).toHaveCount(2);
        await expect(liveBar(page)).toBeVisible();

        await expectNoViolations(page, theme, `/library con la barra, ${screen.name}`);
      });

      test(`/me, ${screen.name}, ${theme}: nessuna violazione AA`, async ({
        page,
        chatBackend,
      }) => {
        await page.setViewportSize(screen.size);
        await chatBackend();
        await useTheme(page, theme);
        await page.goto('/me');
        await expect(page.getByRole('heading', { level: 1, name: 'Tu' })).toBeVisible();
        await expect(
          page.getByTestId('me-daily').getByRole('link', { name: 'Le tue conversazioni' })
        ).toBeVisible();

        await expectNoViolations(page, theme, `/me, ${screen.name}`);
      });
    }
  }
});
