/**
 * @mockup admin-mockups/design_files/page-library-home-and-nav.html
 *
 * La libreria come home — una storia per stato del mockup (#5464, tappa 4 di #5297): default, i due filtri, la
 * libreria vuota, la ricerca senza risultati, il caricamento e l'errore. Le storie stanno in
 * `src/app/(authenticated)/library/_content.stories.tsx`.
 *
 * Strumento locale, fuori dalla CI (vedi `playwright.storybook.config.ts`). I riferimenti sono `*-win32.png`: dopo un
 * cambio di grafica si rigenerano con `pnpm test:storybook:snapshots:update`.
 *
 * Refs: spec, umbrella #2063.
 */

import { test, expect } from '@playwright/test';

const FRAMES = [
  { slug: 'pages-sp4-library-mockup-matrix--frame-09-default', file: 'library-09-default.png' },
  {
    slug: 'pages-sp4-library-mockup-matrix--frame-10-rules-ready',
    file: 'library-10-rules-ready.png',
  },
  { slug: 'pages-sp4-library-mockup-matrix--frame-11-recent', file: 'library-11-recent.png' },
  {
    slug: 'pages-sp4-library-mockup-matrix--frame-13-empty-first-run',
    file: 'library-13-empty-first-run.png',
  },
  {
    slug: 'pages-sp4-library-mockup-matrix--frame-14-search-no-results',
    file: 'library-14-search-no-results.png',
  },
  { slug: 'pages-sp4-library-mockup-matrix--frame-16-loading', file: 'library-16-loading.png' },
  {
    slug: 'pages-sp4-library-mockup-matrix--frame-17-error-state',
    file: 'library-17-error-state.png',
  },
];

for (const { slug, file } of FRAMES) {
  test(`Library ${file.replace(/\.png$/, '')} matches snapshot`, async ({ page }) => {
    await page.goto(`/iframe.html?id=${slug}&viewMode=story`);
    await page.waitForLoadState('domcontentloaded');
    await page.waitForTimeout(2000);
    await expect(page).toHaveScreenshot(file, { fullPage: true });
  });
}
