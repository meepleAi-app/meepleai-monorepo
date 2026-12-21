/**
 * Hides the `next dev` indicator for Playwright specs.
 *
 * Under `next dev` the indicator (`<nextjs-portal>`) sits at the bottom left, over the «Giochi» tab of the bottom
 * bar, and intercepts taps: Playwright waits for the target to be free and it never becomes free. Under
 * `next start` (CI) there is no such element. It is not the page's own: with the service worker blocked it always
 * flags a problem, because the PWA registration fails and logs it with `console.error`.
 *
 * Call it before `page.goto()`: the style is injected once the document is parsed, on every page the test opens.
 * A spec that touches the bottom bar, or a sheet that lands on the bottom left, needs it; a spec that takes
 * screenshots passes `HIDE_DEV_INDICATOR` as the screenshot `style` instead.
 */

import type { Page } from '@playwright/test';

export const HIDE_DEV_INDICATOR = 'nextjs-portal { display: none !important; }';

export async function hideNextDevIndicator(page: Page): Promise<void> {
  await page.addInitScript(css => {
    document.addEventListener('DOMContentLoaded', () => {
      const style = document.createElement('style');
      style.textContent = css;
      document.head.append(style);
    });
  }, HIDE_DEV_INDICATOR);
}
