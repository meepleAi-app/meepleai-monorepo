/**
 * #5406: la chat del gioco sta nella finestra del telefono. La pagina si dava da sé un'altezza,
 * `calc(100dvh - 8rem)`, cioè le due barre dell'app; ma sopra la pagina ci sono anche i banner (verifica dell'email,
 * sessione, stato) e sotto la mano contestuale di una partita in corso aggiungeva uno spaziatore da 64 px. Con una
 * partita in pausa il documento scorreva, e il campo della domanda finiva sotto la barra in basso.
 *
 * Ora la shell ha una modalità «riempi» per le rotte della chat (`fillsViewport`): la radice è alta quanto la finestra,
 * `main` è un flex che non cresce oltre, e la chat ne prende il posto che resta. Si misura nel browser, perché jsdom
 * non fa layout: il documento non scorre, la testata della chat sta sotto la barra in alto, la chat, il campo e «Invia»
 * sopra quella in basso, e un tocco al centro di «Invia» cade su «Invia». La barra in basso, data dal contenuto, era di
 * 68 px contro i 64 che `main` teneva liberi (`pb-16`): ora l'altezza della barra e il margine sono lo stesso token,
 * `--size-mobile-nav-height`.
 *
 * Si arriva dalla pagina del gioco scorsa fino in fondo, come chi tocca «Chiedi alle regole» dopo aver letto la pagina.
 *
 * Su una PR verso `main-dev` Playwright non gira: lo spec si fa girare in locale
 * (`pnpm exec playwright test e2e/flows/game-chat-fits-viewport.spec.ts --project=mobile-chrome --project=desktop-chrome`).
 */

import { expect, type Page, type TestInfo } from '@playwright/test';

import {
  captureScreens,
  FAKE_CATALOG_GAME,
  type FakeGameChatOptions,
} from '../_helpers/fakeGameChatBackend';
import { chatBackendTest as test, questionField } from '../_helpers/gameChatSpecKit';

test.use({ serviceWorkers: 'block' });

const GAME = FAKE_CATALOG_GAME;

async function box(page: Page, locator: ReturnType<Page['locator']>) {
  const b = await locator.boundingBox();
  if (!b) throw new Error('element without a box');
  return b;
}

/** Dalla pagina del gioco, scorsa fino in fondo, alla chat col campo della domanda. */
async function openChatFromTheBottomOfTheGamePage(page: Page): Promise<void> {
  await page.goto(`/library/${GAME.id}`);
  await expect(page.getByRole('button', { name: 'Chiedi alle regole' })).toBeVisible();
  await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));
  await page.getByRole('button', { name: 'Chiedi alle regole' }).click();
  await expect(page).toHaveURL(new RegExp(`/library/${GAME.id}/agent$`));
  await expect(questionField(page)).toBeVisible();
}

/** Il documento non scorre: la pagina è alta quanto la finestra, ed è in cima. */
async function expectDocumentFits(page: Page, where: string): Promise<void> {
  // Il layout si assesta dopo l'idratazione e i banner: si aspetta la condizione, non un tempo.
  await expect
    .poll(() => page.evaluate(() => document.documentElement.scrollHeight - window.innerHeight), {
      message: `${where}: scrollHeight - innerHeight`,
    })
    .toBeLessThanOrEqual(0);
  expect(await page.evaluate(() => window.scrollY), `${where}: scrollY`).toBe(0);
}

const PHONE_CASES: ReadonlyArray<{ readonly name: string; readonly options: FakeGameChatOptions }> =
  [
    {
      name: 'a paused game (the contextual hand at the bottom)',
      options: { currentSession: 'paused' },
    },
    { name: 'no game in progress', options: {} },
    { name: 'the email verification banner', options: { emailVerified: false } },
  ];

test.describe('the game chat fits the phone (#5406)', () => {
  test.skip(
    ({ browserName, isMobile, viewport }) =>
      browserName !== 'chromium' || !isMobile || (viewport?.width ?? Infinity) > 480,
    'Phone in Chromium only (mobile-chrome, 390×844)'
  );

  for (const { name, options } of PHONE_CASES) {
    test(`with ${name}`, async ({ page, chatBackend }, testInfo: TestInfo) => {
      await chatBackend(options);
      await openChatFromTheBottomOfTheGamePage(page);

      await expectDocumentFits(page, name);

      const topBar = await box(page, page.getByTestId('mobile-top-bar'));
      const bottomBar = await box(page, page.getByTestId('mobile-bottom-bar'));
      const back = await box(page, page.getByRole('link', { name: `Torna a ${GAME.title}` }));
      // A question in the field: with the field empty «Invia» is disabled, and a disabled button lets the tap through.
      await questionField(page).fill('Come si vince?');
      const field = await box(page, questionField(page));
      const send = page.getByRole('button', { name: 'Invia la domanda' });
      await expect(send).toBeEnabled();
      const sendBox = await box(page, send);

      // The page ends above the bottom bar: `main` keeps at the bottom as much as the bar is tall. The bar is 68 px from
      // its content, and `main` kept 64 (`pb-16`): the last 4 px of the chat were under it. Now they share a token.
      const chat = await box(page, page.getByTestId('game-chat'));
      expect(chat.y + chat.height, 'the chat ends above the bottom bar').toBeLessThanOrEqual(
        bottomBar.y + 0.5
      );
      // And it reaches it: the chat takes all the height left, with no empty band under the field.
      expect(chat.y + chat.height, 'the chat reaches the bottom bar').toBeGreaterThanOrEqual(
        bottomBar.y - 0.5
      );
      expect(back.y, 'the chat header starts below the top bar').toBeGreaterThanOrEqual(
        topBar.y + topBar.height - 0.5
      );
      expect(field.y + field.height, 'the field ends above the bottom bar').toBeLessThanOrEqual(
        bottomBar.y + 0.5
      );
      expect(sendBox.y + sendBox.height, '«Invia» ends above the bottom bar').toBeLessThanOrEqual(
        bottomBar.y + 0.5
      );

      const hit = await send.evaluate(
        (el, [x, y]) => {
          const at = document.elementFromPoint(x, y);
          return at !== null && el.contains(at);
        },
        [sendBox.x + sendBox.width / 2, sendBox.y + sendBox.height / 2] as const
      );
      expect(hit, 'a tap in the middle of «Invia» lands on it').toBe(true);

      testInfo.annotations.push({
        type: 'measure',
        description: `${name}: bottom bar ${bottomBar.height}px at y ${bottomBar.y}; chat bottom ${
          chat.y + chat.height
        }; field bottom ${field.y + field.height}; «Invia» bottom ${sendBox.y + sendBox.height}`,
      });
      if (options.currentSession === 'paused') {
        await captureScreens(page, testInfo, 'game-chat-fits-viewport-paused');
      }
    });
  }
});

test.describe('the game chat fits the desktop window (#5406)', () => {
  test.skip(
    ({ browserName, isMobile }) => browserName !== 'chromium' || isMobile,
    'Desktop in Chromium only (desktop-chrome)'
  );
  test.use({ viewport: { width: 1280, height: 860 } });

  test('with a paused game, the document does not scroll and the header is below the top bar', async ({
    page,
    chatBackend,
  }) => {
    await chatBackend({ currentSession: 'paused' });
    await openChatFromTheBottomOfTheGamePage(page);

    await expectDocumentFits(page, 'desktop');
    const topBar = await box(page, page.getByTestId('app-top-bar'));
    const back = await box(page, page.getByRole('link', { name: `Torna a ${GAME.title}` }));
    expect(back.y).toBeGreaterThanOrEqual(topBar.y + topBar.height - 0.5);
    // No bottom bar on the desktop: the chat reaches the bottom of the window.
    const chat = await box(page, page.getByTestId('game-chat'));
    const innerHeight = await page.evaluate(() => window.innerHeight);
    expect(
      chat.y + chat.height,
      'the chat reaches the bottom of the window'
    ).toBeGreaterThanOrEqual(innerHeight - 0.5);
  });
});
