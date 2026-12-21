/**
 * #5464 (tappa 4 di #5297, compito 12): la home e la navigazione, sul telefono. La libreria è la home («I miei giochi»), e
 * in basso ci sono tre sezioni: «Giochi», «Serate» e «Tu», senza il pulsante ☰ «Menu navigazione» (il drawer del telefono
 * è stato tolto). «Regole pronte» lascia i giochi col pallino verde, e un tocco su una scheda apre la pagina del gioco.
 *
 * La partita in corso è una barra («Partita in corso», con «Riprendi») in cima a ogni pagina della shell: la legge dal
 * server, quindi c'è su `/library` e su `/me`, e c'è ancora dopo un ricaricamento. Non c'è sulla pagina del gioco della
 * partita (`/library/{id}`, o `/library/private/{id}` per un gioco privato), che ha già la sua; «Riprendi» apre la pagina
 * live. Chiusa la partita, la barra sparisce al ricaricamento. `/dashboard` non è più una pagina: porta alla libreria.
 *
 * Il backend è finto e tenuto in memoria (`FakeGameChatBackend`, `_helpers/fakeGameChatBackend.ts`): serve la home da due
 * giochi (uno del catalogo, uno privato) e la partita che `startGame()` avvia, registra ogni richiesta, e fa fallire il
 * test su qualunque richiesta a `/api/v1/` che nessuna rotta serve, anche dopo la fine del test.
 *
 * Le etichette della navigazione («Giochi», «Serate», «Tu») sono chiavi i18n: la lingua del browser è `it-IT`, perché
 * quella di `playwright.config.ts` è `en-US`.
 *
 * Su una PR verso `main-dev` Playwright non gira: lo spec si fa girare in locale
 * (`pnpm exec playwright test e2e/flows/library-home-and-nav.spec.ts --project=mobile-chrome`).
 */

import { expect, type Page } from '@playwright/test';

import {
  FAKE_CATALOG_GAME,
  FAKE_LIVE_SESSION_ID,
  FAKE_PRIVATE_GAME,
} from '../_helpers/fakeGameChatBackend';
import { chatBackendTest as test, expectSettled } from '../_helpers/gameChatSpecKit';
import { hideNextDevIndicator } from '../_helpers/hideNextDevIndicator';

test.use({ serviceWorkers: 'block', locale: 'it-IT' });
// Il telefono: una sola esecuzione, sul progetto mobile-chrome (390×844). Gli altri progetti lo saltano.
test.skip(
  ({ browserName, isMobile, viewport }) =>
    browserName !== 'chromium' || !isMobile || (viewport?.width ?? Infinity) > 480,
  'Phone in Chromium only (mobile-chrome, 390×844)'
);

const CATALOG = FAKE_CATALOG_GAME;
const PRIVATE = FAKE_PRIVATE_GAME;

const IN_PROGRESS_PATH = /^\/api\/v1\/live-sessions\/in-progress$/;

/** Le schede in basso, le tre sezioni dell'app. */
const bottomBar = (page: Page) => page.getByTestId('mobile-bottom-bar');
/** La barra della partita in corso, in cima alla pagina. */
const liveBar = (page: Page) => page.getByRole('complementary', { name: 'Partita in corso' });
/** Le schede dei giochi della home. */
const gameCards = (page: Page) => page.locator('[data-slot="library-grid-card"]');
const homeHeading = (page: Page) => page.getByRole('heading', { level: 1, name: 'I miei giochi' });
const meHeading = (page: Page) => page.getByRole('heading', { level: 1, name: 'Tu' });

test.describe('la home e le tre sezioni, sul telefono (#5464)', () => {
  // Sotto `next dev` l'indicatore copre la scheda «Giochi» e il tocco non arriva.
  test.beforeEach(async ({ page }) => {
    await hideNextDevIndicator(page);
  });

  test('in basso «Giochi», «Serate» e «Tu» e nessun ☰; «Regole pronte» lascia il gioco col pallino; un tocco apre il gioco', async ({
    page,
    chatBackend,
  }) => {
    await chatBackend();
    await page.goto('/library');
    await expect(homeHeading(page)).toBeVisible();

    // Tre schede, e il ☰ che c'era prima non c'è: si asserisce a pagina disegnata, non a pagina vuota.
    await expect(bottomBar(page).getByRole('link')).toHaveText(['Giochi', 'Serate', 'Tu']);
    await expect(page.getByTestId('bottom-tab-games')).toHaveAttribute('aria-current', 'page');
    await expect(page.getByRole('button', { name: 'Menu navigazione' })).toHaveCount(0);

    // Due giochi, ognuno sulla sua pagina: quello privato non passa dalla pagina del catalogo.
    await expect(gameCards(page)).toHaveCount(2);
    await expect(page.getByRole('link', { name: new RegExp(PRIVATE.title) })).toHaveAttribute(
      'href',
      `/library/private/${PRIVATE.id}`
    );
    // Uno solo ha le regole pronte, e porta il pallino.
    await expect(page.locator('[data-slot="rules-ready-dot"]')).toHaveCount(1);

    const rulesReady = page.getByRole('button', { name: 'Regole pronte' });
    await rulesReady.tap();
    await expect(rulesReady).toHaveAttribute('aria-pressed', 'true');
    await expect(gameCards(page)).toHaveCount(1);
    const card = gameCards(page).first();
    await expect(card).toContainText(CATALOG.title);
    await expect(card.locator('[data-slot="rules-ready-dot"]')).toHaveCount(1);

    await card.tap();
    await expect(page).toHaveURL(new RegExp(`/library/${CATALOG.id}$`));
    await expect(page.getByRole('heading', { level: 1, name: CATALOG.title })).toBeVisible();
  });

  for (const kind of ['catalog', 'private'] as const) {
    const game = kind === 'catalog' ? CATALOG : PRIVATE;
    const gamePath = kind === 'catalog' ? `/library/${game.id}` : `/library/private/${game.id}`;

    test(`con una partita avviata (${kind}): la barra c'è su /library e su /me, anche dopo un ricaricamento, non sulla pagina del gioco, e «Riprendi» apre la partita`, async ({
      page,
      chatBackend,
    }) => {
      const backend = await chatBackend({ privateGame: kind === 'private' });
      backend.startGame();

      await page.goto('/library');
      await expect(homeHeading(page)).toBeVisible();
      await expect(liveBar(page)).toBeVisible();
      await expect(liveBar(page)).toContainText(game.title);
      await expect(liveBar(page)).toContainText('In corso da');
      await expect(liveBar(page)).toContainText('3 giocatori');

      // «Tu», dalla scheda in basso: la barra segue l'utente da una sezione all'altra, e resiste a un ricaricamento.
      await page.getByTestId('bottom-tab-me').tap();
      await expect(page).toHaveURL(/\/me$/);
      await expect(meHeading(page)).toBeVisible();
      await expect(liveBar(page)).toBeVisible();
      await page.reload();
      await expect(meHeading(page)).toBeVisible();
      await expect(liveBar(page)).toBeVisible();

      // La pagina del gioco di quella partita ha già la sua «Partita in corso»: la barra non c'è. Pagina intera, non una
      // navigazione del client: la barra non può restare per una risposta ancora in volo. Prima si aspetta che la
      // pagina abbia chiesto la partita e abbia finito di chiedere, poi si asserisce che la barra non c'è.
      const askedBefore = backend.requests('GET', IN_PROGRESS_PATH).length;
      await page.goto(gamePath);
      await expect(page.getByRole('heading', { level: 1, name: game.title })).toBeVisible();
      await expectSettled(backend);
      expect(backend.requests('GET', IN_PROGRESS_PATH).length).toBeGreaterThan(askedBefore);
      await expect(liveBar(page)).toHaveCount(0);

      // Di nuovo sulla libreria, dalla scheda in basso: la barra torna, e «Riprendi» apre la partita.
      await page.getByTestId('bottom-tab-games').tap();
      await expect(page).toHaveURL(/\/library$/);
      await expect(liveBar(page)).toBeVisible();
      await liveBar(page)
        .getByRole('link', { name: /Riprendi/ })
        .tap();
      await expect(page).toHaveURL(new RegExp(`/sessions/${FAKE_LIVE_SESSION_ID}/live$`));
      await expect(page.getByRole('heading', { level: 1, name: game.title })).toBeVisible();
    });
  }

  test('chiusa la partita, la barra non c’è più al ricaricamento', async ({
    page,
    chatBackend,
  }) => {
    const backend = await chatBackend();
    backend.startGame();
    await page.goto('/library');
    await expect(liveBar(page)).toBeVisible();

    backend.endGame();
    await page.reload();
    await expect(homeHeading(page)).toBeVisible();
    await expectSettled(backend);
    // La pagina ha chiesto la partita due volte (prima e dopo), e la seconda volta il server ha detto 204.
    expect(backend.requests('GET', IN_PROGRESS_PATH).length).toBeGreaterThanOrEqual(2);
    await expect(liveBar(page)).toHaveCount(0);
  });

  test('/dashboard porta alla libreria', async ({ page, chatBackend }) => {
    await chatBackend();
    // Un reindirizzamento 307 di `next.config.js`, prima che la pagina si apra.
    const direct = await page.request.get('/dashboard', { maxRedirects: 0 });
    expect(direct.status()).toBe(307);
    expect(new URL(direct.headers().location ?? '', 'http://localhost').pathname).toBe('/library');

    await page.goto('/dashboard');
    await expect(page).toHaveURL(/\/library$/);
    await expect(homeHeading(page)).toBeVisible();
  });
});
