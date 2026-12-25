/**
 * #5406: la chat del gioco sta nella finestra del telefono. La pagina si dava da sé un'altezza,
 * `calc(100dvh - 8rem)`, cioè le due barre dell'app; ma sopra la pagina ci sono anche i banner (verifica dell'email,
 * sessione, stato) e sotto la mano contestuale di una partita in corso aggiungeva uno spaziatore da 64 px. Con una
 * partita in pausa il documento scorreva, e il campo della domanda finiva sotto la barra in basso. Dal #5464 la mano non
 * c'è più: la partita in corso è la barra sotto le barre in alto, un'altra fascia sopra `main` che la chat deve
 * contare da sé, e il caso della partita in pausa la prova.
 *
 * Ora la shell ha una modalità «riempi» per le rotte della chat (`fillsViewport`): la radice è alta quanto la finestra,
 * `main` è un flex che non cresce oltre, e la chat ne prende il posto che resta. Si misura nel browser, perché jsdom
 * non fa layout: il documento non scorre, la testata della chat sta sotto la barra in alto, la chat, il campo e «Invia»
 * sopra quella in basso, e un tocco al centro di «Invia» cade su «Invia». La barra in basso, data dal contenuto, era di
 * 68 px contro i 64 che `main` teneva liberi (`pb-16`): ora l'altezza della barra e il margine sono lo stesso token,
 * `--size-mobile-nav-height`.
 *
 * Si arriva dalla pagina del gioco toccando «Chiedi alle regole», come fa chi la usa. Ogni caso del telefono asserisce
 * prima la condizione che promette (la barra della partita, il banner, nessuno dei due): se il finto smettesse di
 * produrla, il caso diventerebbe in silenzio quello senza partita. La chat appena aperta è più bassa della finestra,
 * quindi c'è anche una conversazione più alta: deve scorrere dentro la chat, col campo sempre sopra la barra. Sul
 * desktop si misura anche uno stato della rotta (gioco non trovato, lettura fallita): dentro `main` a colonna flex
 * resta largo quanto sulla pagina del gioco.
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
import { askAndWait, chatBackendTest as test, questionField } from '../_helpers/gameChatSpecKit';

test.use({ serviceWorkers: 'block' });

const GAME = FAKE_CATALOG_GAME;

async function box(page: Page, locator: ReturnType<Page['locator']>) {
  const b = await locator.boundingBox();
  if (!b) throw new Error('element without a box');
  return b;
}

/** Dalla pagina del gioco alla chat col campo della domanda, con «Chiedi alle regole». */
async function openChatFromTheGamePage(page: Page): Promise<void> {
  await page.goto(`/library/${GAME.id}`);
  await expect(page.getByRole('button', { name: 'Chiedi alle regole' })).toBeVisible();
  await page.getByRole('button', { name: 'Chiedi alle regole' }).click();
  await expect(page).toHaveURL(new RegExp(`/library/${GAME.id}/agent$`));
  await expect(questionField(page)).toBeVisible();
}

/**
 * Il documento non scorre: la pagina è alta quanto la finestra, ed è in cima. Con il banner dei cookie aperto (#4060)
 * scorre `body`, in un'area alta quanto la finestra meno il banner: neanche quella deve scorrere.
 */
async function expectDocumentFits(page: Page, where: string): Promise<void> {
  // Il layout si assesta dopo l'idratazione e i banner: si aspetta la condizione, non un tempo.
  await expect
    .poll(() => page.evaluate(() => document.documentElement.scrollHeight - window.innerHeight), {
      message: `${where}: scrollHeight - innerHeight`,
    })
    .toBeLessThanOrEqual(0);
  expect(await page.evaluate(() => window.scrollY), `${where}: scrollY`).toBe(0);
  expect(
    await page.evaluate(() => document.body.scrollHeight - document.body.clientHeight),
    `${where}: body scrollHeight - clientHeight`
  ).toBeLessThanOrEqual(0);
}

/** #5464: la barra della partita in corso, sotto le barre in alto: sulla pagina del gioco non c'è, sulla chat sì. */
const liveBar = (page: Page) => page.getByRole('complementary', { name: 'Partita in corso' });
const emailBanner = (page: Page) => page.getByTestId('email-verification-banner');
const cookieBanner = (page: Page) => page.getByTestId('cookie-consent-banner');

const PHONE_CASES: ReadonlyArray<{
  readonly name: string;
  readonly options: FakeGameChatOptions;
  /** La condizione che il caso promette, asserita prima di misurare. */
  readonly expectCase: (page: Page) => Promise<void>;
}> = [
  {
    name: 'a paused game (the bar of the game in progress under the top bar)',
    options: { currentSession: 'paused' },
    expectCase: async page => {
      await expect(liveBar(page)).toBeVisible();
      await expect(liveBar(page)).toContainText('In pausa da');
    },
  },
  {
    name: 'no game in progress',
    options: {},
    expectCase: async page => {
      await expect(liveBar(page)).toHaveCount(0);
      await expect(emailBanner(page)).toHaveCount(0);
      await expect(cookieBanner(page)).toHaveCount(0);
    },
  },
  {
    name: 'the email verification banner',
    options: { emailVerified: false },
    expectCase: async page => {
      await expect(emailBanner(page)).toBeVisible();
    },
  },
  {
    // #4060: chi arriva alla serata con un telefono nuovo apre la chat con il banner dei cookie ancora aperto in fondo.
    // La pagina finisce dove il banner comincia, e la barra in basso gli sta sopra: il campo e «Invia» restano liberi.
    name: 'the cookie banner of a first visit',
    options: { cookieConsent: false },
    expectCase: async page => {
      await expect(cookieBanner(page)).toBeVisible();
      await expect(page.locator('html')).toHaveAttribute('data-cookie-banner');
    },
  },
];

/** Il contenitore che scorre la conversazione, dentro la chat: il più alto fra quelli con `overflow-y` che scorre. */
async function conversationScroll(page: Page) {
  return page.getByTestId('game-chat').evaluate(chat => {
    const scrollers = Array.from(chat.querySelectorAll<HTMLElement>('*')).filter(el =>
      ['auto', 'scroll'].includes(getComputedStyle(el).overflowY)
    );
    const el = scrollers.sort((a, b) => b.scrollHeight - a.scrollHeight)[0];
    return el ? { scrollHeight: el.scrollHeight, clientHeight: el.clientHeight } : null;
  });
}

/** Le domande della conversazione lunga: si fanno finché la conversazione non supera il suo contenitore. */
const LONG_CONVERSATION = [
  'Come si vince?',
  'Quante carte si pescano?',
  'Si può giocare in due?',
  'Quanto dura una partita?',
  'Chi comincia?',
  'Cosa succede se il mazzo finisce?',
  'Si possono scambiare carte?',
  'Come si conta il punteggio?',
] as const;

test.describe('the game chat fits the phone (#5406)', () => {
  test.skip(
    ({ browserName, isMobile, viewport }) =>
      browserName !== 'chromium' || !isMobile || (viewport?.width ?? Infinity) > 480,
    'Phone in Chromium only (mobile-chrome, 390×844)'
  );

  for (const { name, options, expectCase } of PHONE_CASES) {
    test(`with ${name}`, async ({ page, chatBackend }, testInfo: TestInfo) => {
      await chatBackend(options);
      await openChatFromTheGamePage(page);
      await expectCase(page);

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

  // #5464: «Riprendi» è un bersaglio da 44 px (WCAG 2.5.5) con la pillola da 36 px del mockup, e la barra non cresce per
  // questo: i margini negativi del link riprendono i 4 px sopra e sotto. jsdom non fa layout, e il test di classi di
  // `LiveSessionBar.test.tsx` fissa il contratto; qui si misura nel browser.
  test('«Riprendi» is a 44 px target inside a pill of 36 px, within the bar', async ({
    page,
    chatBackend,
  }) => {
    await chatBackend({ currentSession: 'paused' });
    await openChatFromTheGamePage(page);
    await expect(liveBar(page)).toBeVisible();

    const link = liveBar(page).getByRole('link', { name: /Riprendi/ });
    const pill = link.locator('[data-slot="live-session-bar-resume-pill"]');
    const bar = await box(page, liveBar(page));
    const target = await box(page, link);
    const pillBox = await box(page, pill);

    expect(target.height, 'the link is at least 44 px tall').toBeGreaterThanOrEqual(44);
    expect(target.width, 'the link is at least 44 px wide').toBeGreaterThanOrEqual(44);
    expect(pillBox.height, 'the pill keeps the 36 px of the mockup').toBeLessThan(40);
    expect(target.y, 'the target stays inside the bar, top').toBeGreaterThanOrEqual(bar.y - 0.5);
    expect(target.y + target.height, 'the target stays inside the bar, bottom').toBeLessThanOrEqual(
      bar.y + bar.height + 0.5
    );
    // The edges of the 44 px box, outside the pill, are still the link: a tap there goes through.
    for (const y of [target.y + 1, target.y + target.height - 1]) {
      const hit = await link.evaluate(
        (el, [px, py]) => {
          const at = document.elementFromPoint(px, py);
          return at !== null && el.contains(at);
        },
        [target.x + target.width / 2, y] as const
      );
      expect(hit, `a tap at y ${Math.round(y)} lands on «Riprendi»`).toBe(true);
    }
  });

  test('with a conversation taller than the window, it scrolls inside the chat', async ({
    page,
    chatBackend,
  }, testInfo: TestInfo) => {
    await chatBackend({ currentSession: 'paused' });
    await openChatFromTheGamePage(page);
    await expect(liveBar(page)).toBeVisible();

    let asked = 0;
    for (const question of LONG_CONVERSATION) {
      await askAndWait(page, question);
      asked += 1;
      const scroll = await conversationScroll(page);
      if (scroll && scroll.scrollHeight > scroll.clientHeight) break;
    }

    await expectDocumentFits(page, 'long conversation');
    const scroll = await conversationScroll(page);
    expect(scroll, 'the chat has a scrolling conversation').not.toBeNull();
    // Without `min-h-0` on the page, the chat grows with its content and the conversation never scrolls.
    expect(
      scroll!.scrollHeight,
      `the conversation scrolls inside the chat after ${asked} questions`
    ).toBeGreaterThan(scroll!.clientHeight);

    const bottomBar = await box(page, page.getByTestId('mobile-bottom-bar'));
    const chat = await box(page, page.getByTestId('game-chat'));
    const field = await box(page, questionField(page));
    expect(chat.y + chat.height, 'the chat ends at the bottom bar').toBeLessThanOrEqual(
      bottomBar.y + 0.5
    );
    expect(chat.y + chat.height, 'the chat reaches the bottom bar').toBeGreaterThanOrEqual(
      bottomBar.y - 0.5
    );
    expect(field.y + field.height, 'the field ends above the bottom bar').toBeLessThanOrEqual(
      bottomBar.y + 0.5
    );
    testInfo.annotations.push({
      type: 'measure',
      description: `long conversation: ${asked} questions, scrollHeight ${scroll!.scrollHeight} / clientHeight ${
        scroll!.clientHeight
      }; field bottom ${field.y + field.height}, bottom bar at y ${bottomBar.y}`,
    });
  });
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
    await openChatFromTheGamePage(page);
    // The paused game reached the shell (#5464): its bar is under the top bar, in the flow, on the desktop too.
    await expect(liveBar(page)).toBeVisible();

    await expectDocumentFits(page, 'desktop');
    const topBar = await box(page, page.getByTestId('app-top-bar'));
    const bar = await box(page, liveBar(page));
    const back = await box(page, page.getByRole('link', { name: `Torna a ${GAME.title}` }));
    expect(bar.y, 'the bar of the game in progress is below the top bar').toBeGreaterThanOrEqual(
      topBar.y + topBar.height - 0.5
    );
    // The chat header starts under the bar: the page does not subtract the bar itself, the flex does.
    expect(back.y).toBeGreaterThanOrEqual(bar.y + bar.height - 0.5);
    // No bottom bar on the desktop: the chat reaches the bottom of the window.
    const chat = await box(page, page.getByTestId('game-chat'));
    const innerHeight = await page.evaluate(() => window.innerHeight);
    expect(
      chat.y + chat.height,
      'the chat reaches the bottom of the window'
    ).toBeGreaterThanOrEqual(innerHeight - 0.5);
  });

  // On the chat routes `main` is a flex column: a state with `mx-auto` and no `w-full` shrank to its content, about
  // 400 px in the middle of the page, while on the game page it is as wide as the column.
  for (const status of [404, 500] as const) {
    test(`a ${status} state on the chat route is as wide as on the game page`, async ({
      page,
      chatBackend,
    }) => {
      await chatBackend();
      for (const path of [`/api/v1/library/games/${GAME.id}`, `/api/v1/shared-games/${GAME.id}`]) {
        await page.route(`**${path}`, route =>
          route.fulfill({ status, contentType: 'application/json', body: '{}' })
        );
      }
      const state = page.getByTestId(status === 404 ? 'not-found-state' : 'error-state');

      await page.goto(`/library/${GAME.id}`);
      const onThePage = await box(page, state);
      await page.goto(`/library/${GAME.id}/agent`);
      const onTheChat = await box(page, state);

      expect(onTheChat.width, 'state width on the chat route').toBeCloseTo(onThePage.width, 0);
      expect(onTheChat.x, 'state left edge on the chat route').toBeCloseTo(onThePage.x, 0);
    });
  }
});
