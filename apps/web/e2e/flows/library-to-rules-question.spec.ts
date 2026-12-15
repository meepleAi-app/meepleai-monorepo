/**
 * #5367 (tappa 3 di #5297, compito D15): dalla libreria alla domanda sulle regole, sul telefono. La copertina del gioco
 * apre la pagina del gioco, «Chiedi alle regole» la sua chat; la prima domanda crea il thread, la risposta porta il
 * riferimento al manuale, e un tocco apre quella pagina, resa dal PDF. Lo stesso per un gioco privato, sulla sua rotta.
 * Riaprendo il gioco si ritrova l'ultima conversazione, coi riferimenti che il server ha salvato; «Nuova conversazione»
 * ne apre una pulita, e «Le tue conversazioni» le elenca col nome del gioco. Lo stile si sceglie per conversazione. Le
 * regole da caricare fermano la chat prima del campo, e i link vecchi portano alla chat del gioco.
 *
 * Poi i rifiuti, uno per test: la quota, NO_RESULTS, la risposta interrotta, «Continua» rifiutato, la pagina del
 * manuale che non si apre. Ognuno chiama `captureScreens`: le schermate della PR, a 390×844 e a 1280×860, in chiaro e
 * in scuro, allegate al report (D-16). Quota e rifiuti non si producono a comando sullo stack vero.
 *
 * Il backend è finto e tenuto in memoria (`FakeGameChatBackend`, `_helpers/fakeGameChatBackend.ts`): registra ogni
 * richiesta col suo corpo, salva domanda e risposta come il server (D1), e fa fallire il test su qualunque richiesta a
 * `/api/v1/` che nessuna rotta serve, anche dopo la fine del test, finché la pagina chiede. Le asserzioni leggono i
 * corpi delle richieste, non solo lo schermo. Ogni passo ha i suoi test unitari: solo qui si segue la catena intera.
 *
 * Su una PR verso `main-dev` Playwright non gira: lo spec si fa girare in locale
 * (`pnpm exec playwright test e2e/flows/library-to-rules-question.spec.ts --project=mobile-chrome`). Il percorso contro
 * l'API vera del ramo è nella «Verifica finale» del piano (D17).
 */

import { test as base, expect, type Page } from '@playwright/test';

import {
  captureScreens,
  FAKE_ANSWER,
  FAKE_CATALOG_GAME,
  FAKE_CUT_ANSWER,
  FAKE_FOLLOW_UPS,
  FAKE_PRIVATE_GAME,
  FakeGameChatBackend,
  fakeThreadId,
  type FakeGameChatOptions,
} from '../_helpers/fakeGameChatBackend';

/**
 * `chatBackend(...)` costruisce e installa il finto di un test. Il controllo che ogni richiesta abbia avuto una
 * risposta sta nello smontaggio del fixture, che un test saltato non crea: un `afterEach` girerebbe anche sui progetti
 * saltati, e leggerebbe un finto che non c'è.
 */
const test = base.extend<{
  chatBackend: (options?: FakeGameChatOptions) => Promise<FakeGameChatBackend>;
}>({
  // `page`: smontata dopo questo fixture, quindi la pagina è ancora aperta, e chiede ancora, mentre il controllo aspetta.
  chatBackend: async ({ page }, use) => {
    const created: FakeGameChatBackend[] = [];
    await use(async options => {
      const backend = new FakeGameChatBackend(page, options);
      await backend.install();
      created.push(backend);
      return backend;
    });
    for (const backend of created) {
      expect(await backend.settled(), 'the page stops asking the fake backend').toBe(true);
      backend.assertEveryRequestServed();
    }
  },
});

test.use({
  serviceWorkers: 'block',
  // L'ora in cui riparte la quota si dice nel fuso di chi legge: il test la calcola nello stesso.
  timezoneId: 'Europe/Rome',
});
// Il telefono: una sola esecuzione, sul progetto mobile-chrome (390×844). Gli altri progetti lo saltano.
test.skip(
  ({ browserName, isMobile, viewport }) =>
    browserName !== 'chromium' || !isMobile || (viewport?.width ?? Infinity) > 480,
  'Phone in Chromium only (mobile-chrome, 390×844)'
);

const CATALOG = FAKE_CATALOG_GAME;
const PRIVATE = FAKE_PRIVATE_GAME;
const QUESTION = 'Quante carte si pescano a inizio turno?';
const OTHER_QUESTION = 'Si può giocare in due?';

const THREADS_PATH = /^\/api\/v1\/chat-threads$/;
const STREAM_PATH = /^\/api\/v1\/agents\/qa\/stream$/;

/** L'indirizzo della chat del gioco del catalogo, fino alla fine: con la query `query`, se c'è. */
function catalogChatUrl(query = ''): RegExp {
  return new RegExp(`/library/${CATALOG.id}/agent${query.replace('?', '\\?')}$`);
}

/** Il campo della domanda. */
function questionField(page: Page) {
  return page.getByRole('textbox', { name: 'La tua domanda' });
}

/** Scrive `question` nel campo e la invia. */
async function ask(page: Page, question: string): Promise<void> {
  const field = questionField(page);
  await expect(field).toBeEnabled();
  await field.fill(question);
  await page.getByRole('button', { name: 'Invia la domanda' }).click();
}

/** Aspetta la risposta `answer` alla domanda `question`, finita: niente più «Ferma la risposta». */
async function waitForAnswer(page: Page, question: string, answer = FAKE_ANSWER): Promise<void> {
  await expect(page.getByRole('article', { name: 'Domanda' }).last()).toHaveText(question);
  await expect(page.getByRole('article', { name: 'Risposta' }).last()).toContainText(answer);
  await expect(page.getByRole('button', { name: 'Ferma la risposta' })).toHaveCount(0);
}

/** Fa la domanda e aspetta la risposta e il seguito, che arriva per ultimo, a stream chiuso. */
async function askAndWait(page: Page, question: string): Promise<void> {
  await ask(page, question);
  await waitForAnswer(page, question);
  await expect(followUps(page)).toHaveCount(FAKE_FOLLOW_UPS.length);
}

/** Le domande di «Puoi anche chiedere», sotto l'ultima risposta. */
function followUps(page: Page) {
  return page.getByRole('group', { name: 'Puoi anche chiedere' }).getByRole('button');
}

/** Il menu «⋯» della testata, aperto. */
async function openThreadMenu(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Menu della conversazione' }).click();
}

/** La pagina del manuale resa dal PDF, col suo nome accessibile (K9). */
function renderedPage(page: Page, pageNumber: number, name: string) {
  return page.getByRole('img', { name: `Pagina ${pageNumber} di «${name}», resa dal PDF` });
}

/** I corpi delle richieste allo stream, nell'ordine. */
function streamBodies(backend: FakeGameChatBackend): unknown[] {
  return backend.requests('POST', STREAM_PATH).map(request => request.body);
}

/** L'ora di `at` com'è nel campo e nell'avviso della quota: `HH:MM` nel fuso del test. */
function romeTimeOf(at: Date): string {
  return new Intl.DateTimeFormat('it-IT', {
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: 'h23',
    timeZone: 'Europe/Rome',
  }).format(at);
}

test.describe('dalla libreria alla domanda, sul telefono (#5367)', () => {
  test('gioco del catalogo: dalla libreria alla domanda, e la pagina del manuale', async ({
    page,
    chatBackend,
  }) => {
    const backend = await chatBackend();
    await page.goto('/library');

    await page.locator('[data-slot="library-grid-card"]', { hasText: CATALOG.title }).click();
    await expect(page).toHaveURL(new RegExp(`/library/${CATALOG.id}$`));
    await page.getByRole('button', { name: 'Chiedi alle regole' }).click();
    await expect(page).toHaveURL(catalogChatUrl());
    await expect(page.getByRole('heading', { level: 1, name: CATALOG.title })).toBeVisible();

    // La chat vuota: le domande d'avvio col nome del gioco, al più cinque (D10). Aprire la chat non crea thread (D4).
    const starting = page.getByRole('group', { name: 'Prova a chiedere' }).getByRole('button');
    await expect(starting.first()).toContainText(CATALOG.title);
    expect(await starting.count()).toBeLessThanOrEqual(5);
    expect(backend.requests('POST', THREADS_PATH)).toEqual([]);

    await askAndWait(page, QUESTION);

    // La prima domanda crea il thread del gioco, e lo stream chiede in quel thread.
    expect(backend.requests('POST', THREADS_PATH).map(request => request.body)).toEqual([
      expect.objectContaining({ gameId: CATALOG.id }),
    ]);
    expect(streamBodies(backend)).toEqual([
      expect.objectContaining({ gameId: CATALOG.id, query: QUESTION, chatId: fakeThreadId(0) }),
    ]);

    // Una risposta sola: quella salvata ha preso il posto di quella che si scriveva, col suo riferimento.
    const answer = page.getByRole('article', { name: 'Risposta' });
    await expect(answer).toHaveCount(1);
    const reference = answer.getByRole('button', {
      name: `${CATALOG.rulebook.fileName} · p. ${CATALOG.rulebook.page}`,
    });
    await expect(reference).toBeVisible();
    await expect(followUps(page)).toHaveText([...FAKE_FOLLOW_UPS]);

    await reference.click();
    await expect(
      renderedPage(page, CATALOG.rulebook.page, CATALOG.rulebook.fileName)
    ).toBeVisible();
    expect(
      backend.requests('GET', new RegExp(`^/api/v1/pdfs/${CATALOG.rulebook.id}/download$`))
    ).not.toEqual([]);

    await page.getByRole('button', { name: 'Chiudi la pagina' }).click();
    await expect(renderedPage(page, CATALOG.rulebook.page, CATALOG.rulebook.fileName)).toHaveCount(
      0
    );
    await expect(reference).toBeFocused();
  });

  test('gioco privato: la stessa chat sulla rotta privata, riferimento senza pagina', async ({
    page,
    chatBackend,
  }) => {
    const backend = await chatBackend({ privateGame: true });
    await page.goto(`/library/private/${PRIVATE.id}`);
    await expect(page.getByRole('heading', { level: 1, name: PRIVATE.title })).toBeVisible();

    await page.getByRole('button', { name: 'Chiedi alle regole' }).click();
    await expect(page).toHaveURL(new RegExp(`/library/private/${PRIVATE.id}/agent$`));
    await askAndWait(page, QUESTION);

    // Il thread nasce col gioco privato in `gameId` (C-2), e lo stream chiede su quel gioco.
    expect(backend.requests('POST', THREADS_PATH).map(request => request.body)).toEqual([
      expect.objectContaining({ gameId: PRIVATE.id }),
    ]);
    expect(streamBodies(backend)).toEqual([
      expect.objectContaining({ gameId: PRIVATE.id, chatId: fakeThreadId(0) }),
    ]);

    // Senza pagina il riferimento ha solo il nome del PDF, e il visore apre la prima.
    const reference = page
      .getByRole('article', { name: 'Risposta' })
      .getByRole('button', { name: PRIVATE.rulebook.fileName, exact: true });
    await reference.click();
    await expect(renderedPage(page, 1, PRIVATE.rulebook.fileName)).toBeVisible();
    await page.getByRole('button', { name: 'Chiudi la pagina' }).click();
  });

  test('riaprendo il gioco si ritrova l’ultimo thread con i riferimenti', async ({
    page,
    chatBackend,
  }) => {
    const backend = await chatBackend();
    await page.goto(`/library/${CATALOG.id}/agent`);
    await askAndWait(page, QUESTION);

    // Dalla pagina del gioco, «Chiedi alle regole» riapre l'ultima conversazione, senza nominarla nell'indirizzo.
    await page.getByRole('link', { name: `Torna a ${CATALOG.title}` }).click();
    await expect(page).toHaveURL(new RegExp(`/library/${CATALOG.id}$`));
    await page.getByRole('button', { name: 'Chiedi alle regole' }).click();
    await expect(page).toHaveURL(catalogChatUrl());
    await expect(page.getByRole('article', { name: 'Domanda' })).toHaveText([QUESTION]);
    // I follow-up vivono nella sessione: riaprendo non ci sono (decisione dell'utente del 2026-12-14).
    await expect(followUps(page)).toHaveCount(0);

    // Il riferimento viene dal thread salvato, e apre la sua pagina.
    await page
      .getByRole('article', { name: 'Risposta' })
      .getByRole('button', { name: `${CATALOG.rulebook.fileName} · p. ${CATALOG.rulebook.page}` })
      .click();
    await expect(
      renderedPage(page, CATALOG.rulebook.page, CATALOG.rulebook.fileName)
    ).toBeVisible();
    await page.getByRole('button', { name: 'Chiudi la pagina' }).click();

    // «Le tue domande» della pagina del gioco apre la conversazione per id.
    await page.getByRole('link', { name: `Torna a ${CATALOG.title}` }).click();
    await page
      .getByRole('region', { name: 'Le tue domande' })
      .getByRole('link', { name: QUESTION })
      .click();
    await expect(page).toHaveURL(catalogChatUrl(`?thread=${fakeThreadId(0)}`));
    await expect(page.getByRole('article', { name: 'Domanda' })).toHaveText([QUESTION]);
    await expect(page.getByRole('article', { name: 'Risposta' })).toContainText(FAKE_ANSWER);
    // Riaprire non crea thread.
    expect(backend.requests('POST', THREADS_PATH)).toHaveLength(1);
  });

  test('«Nuova conversazione» apre un thread pulito, e /chat elenca i due col nome del gioco', async ({
    page,
    chatBackend,
  }) => {
    const backend = await chatBackend();
    await page.goto(`/library/${CATALOG.id}/agent`);
    await askAndWait(page, QUESTION);

    await openThreadMenu(page);
    await page.getByRole('menuitem', { name: 'Nuova conversazione' }).click();
    await expect(
      page.getByRole('heading', { name: `Cosa vuoi sapere su ${CATALOG.title}?` })
    ).toBeVisible();
    await expect(page.getByRole('article')).toHaveCount(0);

    await askAndWait(page, OTHER_QUESTION);
    await expect(page.getByRole('article', { name: 'Domanda' })).toHaveText([OTHER_QUESTION]);
    // Il secondo thread nasce al primo invio della conversazione nuova, e lo stream chiede in quello.
    expect(backend.requests('POST', THREADS_PATH)).toHaveLength(2);
    expect(streamBodies(backend)).toEqual([
      expect.objectContaining({ query: QUESTION, chatId: fakeThreadId(0) }),
      expect.objectContaining({ query: OTHER_QUESTION, chatId: fakeThreadId(1) }),
    ]);

    await openThreadMenu(page);
    await page.getByRole('menuitem', { name: 'Tutte le conversazioni' }).click();
    await expect(page).toHaveURL(/\/chat$/);
    await expect(
      page.getByRole('heading', { level: 1, name: 'Le tue conversazioni' })
    ).toBeVisible();

    // Una riga per conversazione: il titolo è la prima domanda, sotto il nome del gioco. Ognuna riapre la sua.
    const rows = page.getByRole('link').filter({ hasText: `${CATALOG.title} ·` });
    await expect(rows).toHaveCount(2);
    for (const [index, question] of [QUESTION, OTHER_QUESTION].entries()) {
      const row = rows.filter({ has: page.getByRole('heading', { name: question }) });
      await expect(row).toHaveAttribute(
        'href',
        `/library/${CATALOG.id}/agent?thread=${fakeThreadId(index)}`
      );
    }
  });

  test('lo stile si sceglie per conversazione', async ({ page, chatBackend }) => {
    const backend = await chatBackend();
    await page.goto(`/library/${CATALOG.id}/agent`);
    await askAndWait(page, QUESTION);

    await page.getByRole('button', { name: 'Stile: Auto' }).click();
    await page.getByRole('menuitemradio', { name: /^Risposta secca/ }).click();
    await expect(page.getByRole('button', { name: 'Stile: Risposta secca' })).toBeVisible();
    expect(backend.requests('PATCH', /^\/api\/v1\/chat-threads\/.+\/agent$/)).toEqual([
      {
        method: 'PATCH',
        path: `/api/v1/chat-threads/${fakeThreadId(0)}/agent`,
        body: { agentType: 'secca' },
      },
    ]);

    // La domanda dopo resta nella stessa conversazione, che ora ha lo stile nuovo.
    await askAndWait(page, OTHER_QUESTION);
    expect(backend.requests('POST', THREADS_PATH)).toHaveLength(1);
    expect(streamBodies(backend).at(-1)).toEqual(
      expect.objectContaining({ query: OTHER_QUESTION, chatId: fakeThreadId(0) })
    );

    // Una conversazione nuova riparte dallo stile di sempre.
    await openThreadMenu(page);
    await page.getByRole('menuitem', { name: 'Nuova conversazione' }).click();
    await expect(page.getByRole('button', { name: 'Stile: Auto' })).toBeVisible();
  });

  test('regole da caricare: la chat dice perché e porta al caricamento', async ({
    page,
    chatBackend,
  }) => {
    const backend = await chatBackend({ rules: 'missing' });
    await page.goto(`/library/${CATALOG.id}/agent`);

    await expect(
      page.getByRole('heading', { name: 'Per fare domande servono le regole' })
    ).toBeVisible();
    await expect(page.getByRole('link', { name: 'Carica PDF' })).toHaveAttribute(
      'href',
      `/library/${CATALOG.id}/kb`
    );
    // Il campo non c'è finché le regole non sono pronte, e nessuna domanda parte.
    await expect(questionField(page)).toHaveCount(0);
    expect(backend.requests('POST', STREAM_PATH)).toEqual([]);
    expect(backend.requests('POST', THREADS_PATH)).toEqual([]);
  });

  test('i link vecchi portano alla chat del gioco', async ({ page, chatBackend }) => {
    await chatBackend();
    await page.goto(`/chat/new?game=${CATALOG.id}`);
    await expect(page).toHaveURL(catalogChatUrl());
    await askAndWait(page, QUESTION);

    await page.goto(`/chat/${fakeThreadId(0)}`);
    await expect(page).toHaveURL(catalogChatUrl(`?thread=${fakeThreadId(0)}`));
    await expect(page.getByRole('article', { name: 'Domanda' })).toHaveText([QUESTION]);
  });
});

test.describe('i rifiuti della chat, con le schermate della PR (#5367, D-16)', () => {
  test('la quota spegne il campo e dice quando riparte', async ({
    page,
    chatBackend,
  }, testInfo) => {
    const backend = await chatBackend({ stream: 'quota' });
    await page.goto(`/library/${CATALOG.id}/agent`);
    await ask(page, QUESTION);

    const resetsAt = romeTimeOf(backend.quotaResetsAt);
    const notice = page.getByTestId('tier-limit-exceeded');
    await expect(notice).toContainText('Per oggi le domande sono finite');
    await expect(notice).toContainText(`Il conteggio riparte alle ${resetsAt}.`);
    // Nessun rimando ai piani (#5286).
    await expect(notice.getByRole('link')).toHaveCount(0);
    // La domanda resta, il campo si spegne e dice da quando si può chiedere di nuovo.
    await expect(page.getByRole('article', { name: 'Domanda' })).toHaveText([QUESTION]);
    await expect(questionField(page)).toBeDisabled();
    await expect(questionField(page)).toHaveAttribute(
      'placeholder',
      `Puoi chiedere di nuovo dalle ${resetsAt}`
    );
    await expect(page.getByRole('button', { name: 'Invia la domanda' })).toBeDisabled();

    await captureScreens(page, testInfo, 'quota');
  });

  test('NO_RESULTS col nome del gioco e «Prova a chiedere»', async ({
    page,
    chatBackend,
  }, testInfo) => {
    const backend = await chatBackend({ stream: 'no-results' });
    await page.goto(`/library/${CATALOG.id}/agent`);
    await ask(page, QUESTION);

    await expect(page.getByRole('article', { name: 'Risposta' })).toContainText(
      `Non l'ho trovato nel manuale di ${CATALOG.title}.`
    );
    const suggestions = page.getByRole('group', { name: 'Prova a chiedere' }).getByRole('button');
    await expect(suggestions).toHaveCount(2);
    await captureScreens(page, testInfo, 'no-results');

    // Una domanda suggerita si invia così com'è, nello stesso thread.
    const suggested = (await suggestions.first().textContent()) ?? '';
    await suggestions.first().click();
    await waitForAnswer(page, suggested);
    expect(streamBodies(backend)).toEqual([
      expect.objectContaining({ query: QUESTION, chatId: fakeThreadId(0) }),
      expect.objectContaining({ query: suggested, chatId: fakeThreadId(0) }),
    ]);
  });

  test('risposta interrotta con «Riprova»', async ({ page, chatBackend }, testInfo) => {
    const backend = await chatBackend({ stream: 'interrupted' });
    await page.goto(`/library/${CATALOG.id}/agent`);
    await ask(page, QUESTION);

    const answer = page.getByRole('article', { name: 'Risposta' });
    await expect(answer).toContainText(FAKE_CUT_ANSWER.trim());
    await expect(answer).toContainText('Risposta incompleta');
    await captureScreens(page, testInfo, 'interrupted');

    // «Riprova» rifà la stessa domanda nello stesso thread, e questa volta la risposta arriva intera.
    await answer.getByRole('button', { name: 'Riprova' }).click();
    await waitForAnswer(page, QUESTION);
    await expect(page.getByText('Risposta incompleta')).toHaveCount(0);
    expect(streamBodies(backend)).toEqual([
      expect.objectContaining({ query: QUESTION, chatId: fakeThreadId(0) }),
      expect.objectContaining({ query: QUESTION, chatId: fakeThreadId(0) }),
    ]);
  });

  test('«Continua» rifiutato', async ({ page, chatBackend }, testInfo) => {
    const backend = await chatBackend({ stream: 'continuation-invalid' });
    await page.goto(`/library/${CATALOG.id}/agent`);
    await ask(page, QUESTION);
    await waitForAnswer(page, QUESTION, FAKE_CUT_ANSWER.trim());

    await page.getByRole('button', { name: 'Continua la risposta' }).click();
    const answer = page.getByRole('article', { name: 'Risposta' });
    await expect(answer).toContainText('La risposta resta tagliata');
    // La risposta salvata resta com'è, e «Continua» non c'è più: il gettone non tornerà valido.
    await expect(answer).toContainText(FAKE_CUT_ANSWER.trim());
    await expect(page.getByRole('button', { name: 'Continua la risposta' })).toHaveCount(0);
    expect(streamBodies(backend).at(-1)).toEqual(
      expect.objectContaining({ chatId: fakeThreadId(0), continuationToken: expect.any(String) })
    );

    await captureScreens(page, testInfo, 'continuation-invalid');
  });

  test('la pagina del manuale che non si apre (403)', async ({ page, chatBackend }, testInfo) => {
    await chatBackend({ manualPage: 'forbidden' });
    await page.goto(`/library/${CATALOG.id}/agent`);
    await askAndWait(page, QUESTION);

    await page
      .getByRole('button', { name: `${CATALOG.rulebook.fileName} · p. ${CATALOG.rulebook.page}` })
      .click();
    const viewer = page.getByRole('dialog', { name: CATALOG.rulebook.fileName });
    await expect(viewer.getByText('Questa pagina non si può aprire')).toBeVisible();
    // Un documento tolto resta tolto: nessun «Riprova», solo «Chiudi».
    await expect(viewer.getByRole('button', { name: 'Riprova' })).toHaveCount(0);
    await expect(viewer.getByRole('button', { name: 'Chiudi', exact: true })).toBeVisible();
    await captureScreens(page, testInfo, 'manual-page-forbidden');

    await viewer.getByRole('button', { name: 'Chiudi', exact: true }).click();
    await expect(viewer).toHaveCount(0);
  });
});
