/**
 * #5409: le azioni piccole accanto ai titoli delle sezioni della pagina del gioco («Gestisci ›», «Nuova conversazione
 * ›», «Aggiungi ›») erano alte quanto il loro testo, 16 px, sotto i 44 px di un bersaglio da toccare (WCAG 2.5.5).
 * Ora sono da 44 × 44 px, e i margini negativi le tengono dentro la riga del titolo: la riga non cresce, e il bersaglio
 * non copre la prima scheda della sezione.
 *
 * Si misura nel browser, perché jsdom non fa layout: per ogni azione il box, il suo fondo rispetto alla prima scheda,
 * l'altezza della riga rispetto al titolo, e che un tocco sui bordi del box cada davvero sul controllo.
 *
 * Su una PR verso `main-dev` Playwright non gira: lo spec si fa girare in locale
 * (`pnpm exec playwright test e2e/flows/game-page-section-actions.spec.ts --project=mobile-chrome`).
 */

import { expect, type Locator, type Page } from '@playwright/test';

import { captureScreens, FAKE_CATALOG_GAME } from '../_helpers/fakeGameChatBackend';
import { chatBackendTest as test } from '../_helpers/gameChatSpecKit';

test.use({ serviceWorkers: 'block' });
// Il telefono: una sola esecuzione, sul progetto mobile-chrome (390×844). Gli altri progetti lo saltano.
test.skip(
  ({ browserName, isMobile, viewport }) =>
    browserName !== 'chromium' || !isMobile || (viewport?.width ?? Infinity) > 480,
  'Phone in Chromium only (mobile-chrome, 390×844)'
);

const TARGET = 44;
/** Il telefono del progetto, poi la colonna desktop, dove «Nuova conversazione ›» sta su una riga più larga. */
const SIZES = [
  { width: 390, height: 844 },
  { width: 1280, height: 860 },
] as const;

/** Le tre azioni, ciascuna con la sezione in cui sta. */
const ACTIONS: ReadonlyArray<{
  readonly section: string;
  readonly action: (region: Locator) => Locator;
}> = [
  {
    section: 'Regole e documenti',
    action: region => region.getByRole('link', { name: /Gestisci/ }),
  },
  {
    section: 'Le tue domande',
    action: region => region.getByRole('link', { name: /Nuova conversazione/ }),
  },
  {
    section: 'Regole della casa',
    action: region => region.getByRole('button', { name: /Aggiungi/ }),
  },
];

async function box(locator: Locator) {
  const b = await locator.boundingBox();
  if (!b) throw new Error('element without a box');
  return b;
}

/** Il controllo sotto il punto (x, y) contiene, o è, `locator`? */
async function hitsControl(page: Page, locator: Locator, x: number, y: number): Promise<boolean> {
  const handle = await locator.elementHandle();
  if (!handle) return false;
  return page.evaluate(
    ([el, px, py]) => {
      const hit = document.elementFromPoint(px as number, py as number);
      return hit !== null && (el as Element).contains(hit);
    },
    [handle, x, y] as const
  );
}

test.describe('Game page section actions are 44 px targets (#5409)', () => {
  test('each action is 44 × 44, keeps its title row, and does not cover the first card', async ({
    page,
    chatBackend,
  }, testInfo) => {
    await chatBackend();
    await page.goto(`/library/${FAKE_CATALOG_GAME.id}`);

    for (const size of SIZES) {
      await page.setViewportSize(size);
      await measureActions(page, `${size.width}×${size.height}`);
    }

    await captureScreens(page, testInfo, 'game-page-section-actions');
  });
});

async function measureActions(page: Page, where: string): Promise<void> {
  for (const { section: name, action } of ACTIONS) {
    const section = `${where} ${name}`;
    const region = page.getByRole('region', { name });
    const control = action(region);
    await expect(control).toBeVisible();
    // Al centro della finestra: le barre fisse dell'app (quella in basso sul telefono) coprirebbero i tocchi ai bordi di
    // un'azione che sta in fondo alla finestra, e non è ciò che si misura qui.
    // Istantaneo: `html` ha `scroll-behavior: smooth`, e i box si leggerebbero a scorrimento in corso.
    await control.evaluate(el => el.scrollIntoView({ block: 'center', behavior: 'instant' }));

    const heading = region.getByRole('heading', { level: 2, name });
    // La riga del titolo, e la prima scheda: i primi due figli della sezione.
    const row = region.locator(':scope > :nth-child(1)');
    const firstCard = region.locator(':scope > :nth-child(2)');

    const c = await box(control);
    const h = await box(heading);
    const r = await box(row);
    const card = await box(firstCard);

    expect(c.width, `${section}: width`).toBeGreaterThanOrEqual(TARGET);
    expect(c.height, `${section}: height`).toBeGreaterThanOrEqual(TARGET);
    // La riga è alta quanto il titolo: l'altezza in più del bersaglio la riprendono i margini.
    expect(r.height, `${section}: row height vs title`).toBeLessThanOrEqual(h.height + 0.5);
    // Il bersaglio finisce dove comincia la scheda, non sopra.
    expect(c.y + c.height, `${section}: bottom vs first card`).toBeLessThanOrEqual(card.y + 0.5);

    // Fra l'ultima lettera dell'etichetta e «›» resta uno spazio. In un `inline-flex` lo spazio del testo cade.
    // E l'etichetta sta al centro della riga del titolo, come nel mockup (`.sec h3`, `align-items: center`): i margini
    // del bersaglio sono asimmetrici (-12 sopra, -8 sotto), e senza `pt-1` l'etichetta saliva di 2 px.
    const label = await control.evaluate(el => {
      const label = Array.from(el.childNodes).find(
        node => node.nodeType === Node.TEXT_NODE && (node.textContent ?? '').trim() !== ''
      );
      const arrow = el.querySelector('[aria-hidden="true"]');
      if (!label || !arrow) return { gap: -1, middle: NaN };
      const text = label.textContent ?? '';
      const start = text.search(/\S/);
      const range = document.createRange();
      range.setStart(label, start);
      range.setEnd(label, start + text.trim().length);
      const rect = range.getBoundingClientRect();
      return {
        gap: arrow.getBoundingClientRect().left - rect.right,
        middle: rect.top + rect.height / 2,
      };
    });
    expect(label.gap, `${section}: space before the arrow`).toBeGreaterThanOrEqual(2);
    const titleMiddle = await heading.evaluate(el => {
      const range = document.createRange();
      range.selectNodeContents(el);
      const rect = range.getBoundingClientRect();
      return rect.top + rect.height / 2;
    });
    expect(
      Math.abs(label.middle - titleMiddle),
      `${section}: label centred on the title (${label.middle} vs ${titleMiddle})`
    ).toBeLessThanOrEqual(1);

    const cx = c.x + c.width / 2;
    expect(await hitsControl(page, control, cx, c.y + 2), `${section}: top edge`).toBe(true);
    expect(
      await hitsControl(page, control, cx, c.y + c.height - 2),
      `${section}: bottom edge`
    ).toBe(true);
  }
}
