/**
 * @vitest-environment jsdom
 *
 * GamePage — la pagina del gioco (#5315, tappa 2 di #5297): la fascia con i due pulsanti, poi le sezioni nell'ordine
 * del mockup (page-game-and-who-plays.html, state-01-default e state-04-private). La pagina vera sopra il client finto
 * (`@/lib/api`) e l'utente finto (`@/actions/auth`, la fonte di `useCurrentUser`).
 *
 * «Gioca adesso» apre il foglio «Chi gioca?». «Chiedi alle regole» fa una cosa diversa per ogni stato delle regole
 * (decisione 9 del piano, mockup state-02 e state-03): pronte → la chat; in preparazione → un avviso; da caricare → un
 * avviso che lo dice, con il caricamento; bloccate → la dichiarazione di possesso, o, da un gioco nella lista dei
 * desideri, un avviso. Premuto durante la prima lettura dello stato aspetta la risposta; dopo un guasto che non è il 404
 * apre la chat, che se non può rispondere lo dice con il suo messaggio.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import {
  act,
  fireEvent,
  render as rtlRender,
  screen,
  waitFor,
  within,
} from '@testing-library/react';

import { ItalianIntl } from '@/test-utils/intl-wrapper';

// #5407: the page counts of the PDF lists are plurals of the catalogue, so these screens need a provider.
const render = (...args: Parameters<typeof rtlRender>) =>
  rtlRender(args[0], { wrapper: ItalianIntl, ...args[1] });
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { documentsByGameKeys } from '@/hooks/queries/useDocumentsByGame';
import { gameRulesStatusKeys } from '@/hooks/queries/useGameRulesStatus';
import { libraryKeys } from '@/hooks/queries/useLibrary';
import { NotFoundError, ServerError } from '@/lib/api/core/errors';
import type { GamePlaySummaryDto } from '@/lib/api/schemas/live-sessions.schemas';
import type { KnowledgeBaseStatus } from '@/lib/api/schemas/knowledge-base.schemas';
import { OwnershipResultSchema, type OwnershipResult } from '@/lib/api/schemas/ownership.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { GamePage } from '../GamePage';
import type { GamePageModel } from '../game-page-model';

const push = vi.fn();
vi.mock('next/navigation', () => ({
  useRouter: () => ({ push, replace: vi.fn(), back: vi.fn(), prefetch: vi.fn() }),
}));

vi.mock('@/actions/auth', () => ({ getCurrentUser: vi.fn() }));

vi.mock('@/components/layout/Toast', () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn(), loading: vi.fn() },
}));

vi.mock('@/lib/api', () => ({
  api: {
    knowledgeBase: { getEmbeddingStatus: vi.fn() },
    liveSessions: {
      getGamePlaySummary: vi.fn(),
      getRecentCompanions: vi.fn(),
      createSession: vi.fn(),
    },
    chat: { getThreadsByGame: vi.fn() },
    documents: { getDocumentsByGame: vi.fn() },
    agentMemory: {
      getGameMemory: vi.fn(),
      addHouseRule: vi.fn(),
      updateHouseRule: vi.fn(),
      removeHouseRule: vi.fn(),
    },
    library: { declareOwnership: vi.fn() },
    gameToolkit: { getToolkitScoringByGame: vi.fn(), getToolkitScoringByPrivateGame: vi.fn() },
    sessions: { getQuota: vi.fn() },
    pdf: { uploadPdf: vi.fn() },
  },
}));

const ME = {
  id: '11111111-1111-4111-8111-111111111111',
  email: 'aaron@example.com',
  displayName: 'Aaron',
  role: 'user',
};
const GAME_ID = '22222222-2222-4222-8222-222222222222';
const PRIVATE_ID = '33333333-3333-4333-8333-333333333333';
const SESSION_ID = '55555555-5555-4555-8555-555555555555';

const CATALOG: GamePageModel = {
  kind: 'catalog',
  id: GAME_ID,
  title: 'Wingspan',
  tint: 'Bosco',
  coverUrl: null,
  meta: '1–5 giocatori · 70 min',
  description: 'Gli uccelli arrivano nella tua riserva naturale.',
  specs: [{ label: 'Età', value: '10+' }],
  links: {
    chat: `/library/${GAME_ID}/agent`,
    upload: `/library/${GAME_ID}/kb`,
    documents: `/library/${GAME_ID}/kb`,
    catalog: `/games/${GAME_ID}?vista=catalogo`,
    toolkitSetup: null,
  },
  cover: { custom: false },
  ownership: 'declarable',
};

const PRIVATE: GamePageModel = {
  kind: 'private',
  id: PRIVATE_ID,
  title: 'Il gioco di Marco',
  tint: 'Terracotta',
  coverUrl: null,
  meta: 'gioco privato · 2–6 giocatori · 45 min',
  description: null,
  specs: [{ label: 'Giocatori', value: '2–6' }],
  links: {
    chat: `/library/private/${PRIVATE_ID}/agent`,
    upload: null,
    documents: null,
    catalog: null,
    toolkitSetup: `/library/private/${PRIVATE_ID}/toolkit/configure`,
  },
  cover: null,
  ownership: 'none',
};

function kbStatus(overrides: Partial<KnowledgeBaseStatus> = {}): KnowledgeBaseStatus {
  return {
    status: 'Completed',
    progress: 100,
    totalChunks: 40,
    processedChunks: 40,
    indexedDocumentCount: 1,
    readinessErrorCode: null,
    ...overrides,
  };
}

const READY = kbStatus();
const PROCESSING = kbStatus({
  status: 'Embedding',
  indexedDocumentCount: 0,
  readinessErrorCode: 'DOCUMENT_PROCESSING',
});
const MISSING = kbStatus({ status: 'Pending', indexedDocumentCount: 0, totalChunks: 0 });

function locked(): NotFoundError {
  return new NotFoundError({
    message: 'HTTP 404',
    endpoint: `/api/v1/knowledge-base/${GAME_ID}/status`,
  });
}

/** What `api.library.declareOwnership` resolves with: the schema's own parse, so a fixture cannot drift from it. */
function ownership(kbCardCount: number): OwnershipResult {
  return OwnershipResultSchema.parse({
    gameState: 'Owned',
    ownershipDeclaredAt: '2026-12-12T10:00:00Z',
    hasRagAccess: true,
    kbCardCount,
    isRagPublic: false,
  });
}

const SUMMARY: GamePlaySummaryDto = {
  active: { id: SESSION_ID, status: 'InProgress', startedAt: null, playerCount: 3 },
  lastCompleted: null,
};

interface Mocks {
  getEmbeddingStatus: Mock;
  getGamePlaySummary: Mock;
  getRecentCompanions: Mock;
  getThreadsByGame: Mock;
  getDocumentsByGame: Mock;
  getGameMemory: Mock;
  declareOwnership: Mock;
  getCurrentUser: Mock;
  toastSuccess: Mock;
}

async function mocks(): Promise<Mocks> {
  const { api } = await import('@/lib/api');
  const { getCurrentUser } = await import('@/actions/auth');
  const { toast } = await import('@/components/layout/Toast');
  return {
    getEmbeddingStatus: api.knowledgeBase.getEmbeddingStatus as Mock,
    getGamePlaySummary: api.liveSessions.getGamePlaySummary as Mock,
    getRecentCompanions: api.liveSessions.getRecentCompanions as Mock,
    getThreadsByGame: api.chat.getThreadsByGame as Mock,
    getDocumentsByGame: api.documents.getDocumentsByGame as Mock,
    getGameMemory: api.agentMemory.getGameMemory as Mock,
    declareOwnership: api.library.declareOwnership as Mock,
    getCurrentUser: getCurrentUser as unknown as Mock,
    toastSuccess: toast.success as Mock,
  };
}

function renderPage(model: GamePageModel = CATALOG, sheetOpenOnMount?: boolean) {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
  render(
    <QueryClientProvider client={queryClient}>
      <GamePage model={model} sheetOpenOnMount={sheetOpenOnMount} />
    </QueryClientProvider>
  );
  return { queryClient };
}

function askButton(): HTMLElement {
  return screen.getByRole('button', { name: /Chiedi alle regole/ });
}

/** The page's notice under the band: in a live region of its own, not the band's rules pill. */
function noticeRegion(title: string): HTMLElement {
  const region = screen.getByText(title).closest<HTMLElement>('[role="status"]');
  if (!region) throw new Error(`«${title}» is not in a status region`);
  expect(screen.getByRole('banner')).not.toContainElement(region);
  return region;
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(res => {
    resolve = res;
  });
  return { promise, resolve };
}

beforeEach(async () => {
  vi.clearAllMocks();
  const m = await mocks();
  m.getCurrentUser.mockResolvedValue({ success: true, user: ME });
  m.getEmbeddingStatus.mockResolvedValue(READY);
  m.getGamePlaySummary.mockResolvedValue(SUMMARY);
  m.getRecentCompanions.mockResolvedValue([]);
  m.getThreadsByGame.mockResolvedValue([]);
  m.getDocumentsByGame.mockResolvedValue([]);
  m.getGameMemory.mockResolvedValue(null);
  const { api } = await import('@/lib/api');
  (api.gameToolkit.getToolkitScoringByGame as Mock).mockResolvedValue([]);
  (api.gameToolkit.getToolkitScoringByPrivateGame as Mock).mockResolvedValue([]);
});

describe('GamePage — impaginazione', () => {
  it('la fascia del gioco, poi le sezioni nell’ordine del mockup', async () => {
    renderPage();
    expect(screen.getByRole('heading', { level: 1, name: 'Wingspan' })).toBeInTheDocument();
    await screen.findByRole('heading', { level: 2, name: 'Partita in corso' });
    expect(
      screen.getAllByRole('heading', { level: 2 }).map(heading => heading.textContent)
    ).toEqual([
      'Partita in corso',
      'Ultima partita',
      'Le tue domande',
      'Regole e documenti',
      'Regole della casa',
      'Strumenti',
      'Informazioni',
    ]);
  });

  it('il gioco privato ha le stesse sezioni, senza le regole della casa', async () => {
    renderPage(PRIVATE);
    await screen.findByRole('heading', { level: 2, name: 'Partita in corso' });
    expect(
      screen.getAllByRole('heading', { level: 2 }).map(heading => heading.textContent)
    ).toEqual([
      'Partita in corso',
      'Ultima partita',
      'Le tue domande',
      'Regole e documenti',
      'Strumenti',
      'Informazioni',
    ]);
    const { api } = await import('@/lib/api');
    expect(api.agentMemory.getGameMemory).not.toHaveBeenCalled();
  });

  it('legge le partite del gioco privato come gioco privato', async () => {
    const m = await mocks();
    renderPage(PRIVATE);
    await waitFor(() =>
      expect(m.getGamePlaySummary).toHaveBeenCalledWith({ privateGameId: PRIVATE_ID })
    );
    expect(m.getEmbeddingStatus).toHaveBeenCalledWith(PRIVATE_ID);
    expect(m.getThreadsByGame).toHaveBeenCalledWith(PRIVATE_ID);
    expect(m.getDocumentsByGame).toHaveBeenCalledWith(PRIVATE_ID);
  });

  it('la pagina sta nella tinta del gioco', () => {
    renderPage();
    expect(screen.getByRole('banner', { name: 'Wingspan' })).toHaveAttribute('data-tint', 'Bosco');
  });

  // jsdom has no layout: what is checked is the pairing. The sections sit in `max-w-6xl` (72rem) with `lg:px-8`; the
  // band, full width for its tint, pads its content by max(2rem, (100% − 72rem) / 2 + 2rem), which is the left edge of
  // that content. Tailwind 4.3.3 compiles the class to `padding-inline: max(2rem, calc((100% - 72rem) / 2 + 2rem))`.
  it('da lg il contenuto della fascia comincia dove cominciano le sezioni', async () => {
    renderPage();
    const last = await screen.findByRole('region', { name: 'Ultima partita' });
    const columns = last.parentElement?.parentElement;
    expect(columns).toHaveClass('mx-auto', 'max-w-6xl', 'lg:px-8');
    expect(screen.getByRole('banner', { name: 'Wingspan' })).toHaveClass(
      'lg:px-[max(2rem,calc((100%_-_72rem)/2_+_2rem))]'
    );
    expect(screen.getByRole('banner', { name: 'Wingspan' })).not.toHaveClass('lg:px-8');
  });

  // «Riprendi» draws `bg-tint-cta`, whose variables exist only under a `[data-tint]`: the band's own scope does not
  // reach the sections, so the page needs one of its own.
  it('anche le sezioni stanno nella tinta: «Riprendi» ha la sua tinta fuori dalla fascia', async () => {
    renderPage();
    const active = await screen.findByRole('region', { name: 'Partita in corso' });
    const scope = within(active)
      .getByRole('link', { name: /Riprendi/ })
      .closest('[data-tint]');
    expect(scope).toHaveAttribute('data-tint', 'Bosco');
    expect(scope).not.toBe(screen.getByRole('banner', { name: 'Wingspan' }));
  });
});

describe('GamePage — «Gioca adesso»', () => {
  it('apre il foglio «Chi gioca?» per questo gioco', async () => {
    renderPage();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Gioca adesso/ }));
    expect(
      await screen.findByRole('dialog', { name: 'Chi gioca a Wingspan?' })
    ).toBeInTheDocument();
  });

  it('con `sheetOpenOnMount` il foglio è aperto da subito (`?play=1`)', async () => {
    renderPage(CATALOG, true);
    expect(
      await screen.findByRole('dialog', { name: 'Chi gioca a Wingspan?' })
    ).toBeInTheDocument();
  });

  // Opened on arrival, the sheet had nothing focused before it: without a place to go back to, the focus would fall
  // on the page body and a keyboard user would start again from the top.
  it('aperto all’arrivo, chiuso riporta il fuoco su «Gioca adesso»', async () => {
    renderPage(CATALOG, true);
    const sheet = await screen.findByRole('dialog', { name: 'Chi gioca a Wingspan?' });
    fireEvent.keyDown(sheet, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(screen.getByRole('button', { name: /Gioca adesso/ })).toHaveFocus());
  });

  it('funziona anche senza regole: un gioco senza PDF si gioca', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(MISSING);
    renderPage(PRIVATE);
    await screen.findByText('Regole da caricare');
    fireEvent.click(screen.getByRole('button', { name: /Gioca adesso/ }));
    expect(
      await screen.findByRole('dialog', { name: 'Chi gioca a Il gioco di Marco?' })
    ).toBeInTheDocument();
  });
});

describe('GamePage — «Chiedi alle regole»', () => {
  it('regole pronte, gioco del catalogo: la chat del gioco', async () => {
    renderPage();
    await screen.findByText('Regole pronte');
    fireEvent.click(askButton());
    expect(push).toHaveBeenCalledWith(`/library/${GAME_ID}/agent`);
  });

  it('regole pronte, gioco privato: la chat del gioco privato', async () => {
    renderPage(PRIVATE);
    await screen.findByText('Regole pronte');
    fireEvent.click(askButton());
    expect(push).toHaveBeenCalledWith(`/library/private/${PRIVATE_ID}/agent`);
    expect(push).toHaveBeenCalledTimes(1);
  });

  it('regole in preparazione: l’avviso, e nessuna chat', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(PROCESSING);
    renderPage();
    await screen.findByText('Regole in preparazione');
    expect(screen.queryByText('Le regole sono in preparazione')).not.toBeInTheDocument();

    fireEvent.click(askButton());

    expect(screen.getByText('Le regole sono in preparazione')).toBeInTheDocument();
    expect(push).not.toHaveBeenCalled();
  });

  it('l’avviso se ne va quando le regole diventano pronte', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(PROCESSING);
    const { queryClient } = renderPage();
    await screen.findByText('Regole in preparazione');
    fireEvent.click(askButton());
    expect(screen.getByText('Le regole sono in preparazione')).toBeInTheDocument();

    // What the polling of the rules status brings once the PDF is indexed.
    act(() => {
      queryClient.setQueryData(gameRulesStatusKeys.byGame(GAME_ID), READY);
    });

    expect(await screen.findByText('Regole pronte')).toBeInTheDocument();
    expect(screen.queryByText('Le regole sono in preparazione')).not.toBeInTheDocument();
  });

  it('l’avviso non promette una notifica che il server non manda a chi guarda', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(PROCESSING);
    renderPage();
    await screen.findByText('Regole in preparazione');
    fireEvent.click(askButton());
    expect(screen.getByText('Le regole sono in preparazione')).toBeInTheDocument();
    expect(screen.queryByText(/avvis/i)).not.toBeInTheDocument();
  });

  it('regole da caricare, gioco del catalogo: lo dice, e porta alla pagina dei documenti', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(MISSING);
    renderPage();
    await screen.findByText('Regole da caricare');
    expect(screen.queryByText('Per fare domande servono le regole')).not.toBeInTheDocument();

    fireEvent.click(askButton());

    const notice = noticeRegion('Per fare domande servono le regole');
    expect(within(notice).getByRole('link', { name: 'Carica il PDF' })).toHaveAttribute(
      'href',
      `/library/${GAME_ID}/kb`
    );
    expect(push).not.toHaveBeenCalled();
  });

  it('regole da caricare, gioco privato: lo dice, e il caricamento parte dall’avviso', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(MISSING);
    renderPage(PRIVATE);
    await screen.findByText('Regole da caricare');

    fireEvent.click(askButton());

    const notice = noticeRegion('Per fare domande servono le regole');
    expect(within(notice).queryByRole('link')).not.toBeInTheDocument();
    fireEvent.click(within(notice).getByRole('button', { name: 'Carica il PDF' }));
    // The upload of the documents section: first the copyright declaration, then the file.
    expect(await screen.findByRole('alertdialog')).toHaveTextContent('Confermo e carico');
    expect(push).not.toHaveBeenCalled();
  });

  it('l’avviso delle regole da caricare non promette una notifica che il server non manda', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(MISSING);
    renderPage(PRIVATE);
    await screen.findByText('Regole da caricare');
    fireEvent.click(askButton());
    expect(noticeRegion('Per fare domande servono le regole')).not.toHaveTextContent(/avvis/i);
  });

  it('l’avviso delle regole da caricare se ne va quando il PDF arriva', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(MISSING);
    const { queryClient } = renderPage(PRIVATE);
    await screen.findByText('Regole da caricare');
    fireEvent.click(askButton());
    expect(screen.getByText('Per fare domande servono le regole')).toBeInTheDocument();

    act(() => {
      queryClient.setQueryData(gameRulesStatusKeys.byGame(PRIVATE_ID), PROCESSING);
    });

    expect(await screen.findByText('Regole in preparazione')).toBeInTheDocument();
    expect(screen.queryByText('Per fare domande servono le regole')).not.toBeInTheDocument();
  });

  it('regole bloccate: la dichiarazione di possesso, poi lo stato delle regole riletto', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockRejectedValueOnce(locked()).mockResolvedValue(READY);
    m.declareOwnership.mockResolvedValue(ownership(2));
    const { queryClient } = renderPage();
    const invalidate = vi.spyOn(queryClient, 'invalidateQueries');
    await screen.findByText('Regole: dichiara di avere il gioco');

    fireEvent.click(askButton());
    const dialog = await screen.findByRole('alertdialog', { name: 'Possiedi Wingspan?' });
    fireEvent.click(within(dialog).getByRole('checkbox'));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Conferma Possesso' }));

    await waitFor(() => expect(m.declareOwnership).toHaveBeenCalledWith(GAME_ID));
    expect(await screen.findByText('Regole pronte')).toBeInTheDocument();
    expect(m.getEmbeddingStatus).toHaveBeenCalledTimes(2);
    expect(m.toastSuccess).toHaveBeenCalledWith(
      "Possesso dichiarato: l'assistente può consultare il manuale di Wingspan."
    );
    // The library detail carries the ownership (`hasRagAccess`): the route that built the model reads it again.
    expect(invalidate).toHaveBeenCalledWith({ queryKey: libraryKeys.gameDetail(GAME_ID) });
    // The documents the user may open change with the ownership: the list is read again too.
    expect(invalidate).toHaveBeenCalledWith({ queryKey: documentsByGameKeys.byGame(GAME_ID) });
    expect(push).not.toHaveBeenCalled();
  });

  // `kbCardCount` counts the PDFs the answers read: 0 also when a manual is there but is still being read, is out of
  // the answers, or is someone else's. The toast does not say there is no manual, and points nowhere: it shows at the
  // bottom of the screen (Sonner's default), the state of the rules is in the band at the top of the page.
  it('regole bloccate e nessun manuale per le risposte: non afferma che il manuale manchi', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockRejectedValueOnce(locked()).mockResolvedValue(MISSING);
    m.declareOwnership.mockResolvedValue(ownership(0));
    renderPage();
    await screen.findByText('Regole: dichiara di avere il gioco');
    fireEvent.click(askButton());
    const dialog = await screen.findByRole('alertdialog', { name: 'Possiedi Wingspan?' });
    fireEvent.click(within(dialog).getByRole('checkbox'));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Conferma Possesso' }));

    await waitFor(() =>
      expect(m.toastSuccess).toHaveBeenCalledWith(
        "Possesso dichiarato. Per Wingspan l'assistente non può ancora consultare un manuale."
      )
    );
  });

  it('regole bloccate per un gioco nella lista dei desideri: lo dice, senza offrire una dichiarazione che il server rifiuta', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockRejectedValue(locked());
    renderPage({ ...CATALOG, ownership: 'wishlist' });
    // The pill says what is true, not an instruction the page would then refuse.
    await screen.findByText('Regole: solo per chi ha il gioco');
    expect(screen.queryByText('Regole: dichiara di avere il gioco')).not.toBeInTheDocument();

    fireEvent.click(askButton());

    expect(noticeRegion('Le regole sono di chi ha il gioco')).toHaveTextContent(
      'lista dei desideri'
    );
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(push).not.toHaveBeenCalled();
  });

  it('l’avviso della lista dei desideri se ne va quando le regole non sono più bloccate', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockRejectedValue(locked());
    const { queryClient } = renderPage({ ...CATALOG, ownership: 'wishlist' });
    await screen.findByText('Regole: solo per chi ha il gioco');
    fireEvent.click(askButton());
    expect(screen.getByText('Le regole sono di chi ha il gioco')).toBeInTheDocument();

    act(() => {
      queryClient.setQueryData(gameRulesStatusKeys.byGame(GAME_ID), READY);
    });

    expect(await screen.findByText('Regole pronte')).toBeInTheDocument();
    expect(screen.queryByText('Le regole sono di chi ha il gioco')).not.toBeInTheDocument();
  });

  it('un 404 sullo stato di un gioco privato non chiede una dichiarazione: nessuna pastiglia, e la chat', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockRejectedValue(locked());
    const { queryClient } = renderPage(PRIVATE);
    await waitFor(() =>
      expect(queryClient.getQueryState(gameRulesStatusKeys.byGame(PRIVATE_ID))?.status).toBe(
        'error'
      )
    );

    fireEvent.click(askButton());

    expect(screen.getByTestId('game-band-rules-pending')).toBeInTheDocument();
    expect(screen.queryByText(/Regole:/)).not.toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(push).toHaveBeenCalledWith(`/library/private/${PRIVATE_ID}/agent`);
  });

  it('premuto durante la prima lettura dello stato aspetta la risposta, poi fa ciò che lo stato dice', async () => {
    const m = await mocks();
    const status = deferred<KnowledgeBaseStatus>();
    m.getEmbeddingStatus.mockReturnValue(status.promise);
    renderPage();
    expect(screen.getByTestId('game-band-rules-pending')).toBeInTheDocument();

    fireEvent.click(askButton());
    // No chat opened at random: the rules may well be missing.
    expect(push).not.toHaveBeenCalled();

    await act(async () => {
      status.resolve(MISSING);
    });

    expect(await screen.findByText('Per fare domande servono le regole')).toBeInTheDocument();
    expect(push).not.toHaveBeenCalled();
  });

  it('premuto durante la prima lettura, con le regole pronte apre la chat, una volta', async () => {
    const m = await mocks();
    const status = deferred<KnowledgeBaseStatus>();
    m.getEmbeddingStatus.mockReturnValue(status.promise);
    renderPage();

    fireEvent.click(askButton());
    fireEvent.click(askButton());
    expect(push).not.toHaveBeenCalled();

    await act(async () => {
      status.resolve(READY);
    });

    await waitFor(() => expect(push).toHaveBeenCalledWith(`/library/${GAME_ID}/agent`));
    expect(push).toHaveBeenCalledTimes(1);
  });

  it('un guasto sullo stato (500): nessuna pastiglia, e il pulsante apre la chat', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockRejectedValue(
      new ServerError({
        message: 'Internal server error',
        endpoint: `/api/v1/knowledge-base/${GAME_ID}/status`,
      })
    );
    const { queryClient } = renderPage();
    // The hook asks a fault once more before giving up (useGameRulesStatus): wait for the error itself, not for the
    // second request, during which the status is still unknown because it is loading.
    await waitFor(
      () =>
        expect(queryClient.getQueryState(gameRulesStatusKeys.byGame(GAME_ID))?.status).toBe(
          'error'
        ),
      { timeout: 4000 }
    );
    expect(m.getEmbeddingStatus).toHaveBeenCalledTimes(2);

    fireEvent.click(askButton());

    expect(screen.getByTestId('game-band-rules-pending')).toBeInTheDocument();
    expect(push).toHaveBeenCalledWith(`/library/${GAME_ID}/agent`);
    expect(screen.queryByText('Per fare domande servono le regole')).not.toBeInTheDocument();
  });
});

describe('GamePage — dati nelle sezioni', () => {
  it('«Riprendi» porta alla partita in corso, e «Strumenti» al suo segnapunti', async () => {
    renderPage();
    const active = await screen.findByRole('region', { name: 'Partita in corso' });
    expect(within(active).getByRole('link', { name: /Riprendi/ })).toHaveAttribute(
      'href',
      `/sessions/${SESSION_ID}/live`
    );
    const tools = screen.getByRole('region', { name: 'Strumenti' });
    expect(
      await within(tools).findByRole('link', { name: /Segnapunti della partita in corso/ })
    ).toHaveAttribute('href', `/library/${GAME_ID}/toolkit/${SESSION_ID}`);
  });

  it('«Nuova conversazione» apre una conversazione pulita, solo con le regole pronte', async () => {
    renderPage();
    await screen.findByText('Regole pronte');
    const questions = screen.getByRole('region', { name: 'Le tue domande' });
    expect(within(questions).getByRole('link', { name: 'Nuova conversazione' })).toHaveAttribute(
      'href',
      `/library/${GAME_ID}/agent?new=1`
    );
  });

  it('«Nuova conversazione» del gioco privato apre la sua chat', async () => {
    renderPage(PRIVATE);
    await screen.findByText('Regole pronte');
    const questions = screen.getByRole('region', { name: 'Le tue domande' });
    expect(within(questions).getByRole('link', { name: 'Nuova conversazione' })).toHaveAttribute(
      'href',
      `/library/private/${PRIVATE_ID}/agent?new=1`
    );
  });

  it('senza regole pronte «Nuova conversazione» non c’è: aprirebbe una chat che poi rifiuta', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(MISSING);
    renderPage();
    await screen.findByText('Regole da caricare');
    const questions = screen.getByRole('region', { name: 'Le tue domande' });
    expect(within(questions).queryByRole('link', { name: /Nuova/ })).not.toBeInTheDocument();
  });

  it('l’elenco dei documenti si rilegge finché la fascia dice che un PDF è in lavorazione', async () => {
    const m = await mocks();
    const embedding = {
      id: '66666666-6666-4666-8666-666666666666',
      gameId: GAME_ID,
      fileName: 'Regolamento.pdf',
      filePath: 'pdfs/regolamento.pdf',
      fileSizeBytes: 1024,
      uploadedAt: '2026-12-01T10:00:00Z',
      processedAt: null,
      pageCount: 24,
      processingState: 'Embedding',
    };
    m.getEmbeddingStatus.mockResolvedValue(PROCESSING);
    m.getDocumentsByGame
      .mockResolvedValueOnce([embedding])
      .mockResolvedValue([{ ...embedding, processingState: 'Ready' }]);
    renderPage();
    const documents = screen.getByRole('region', { name: 'Regole e documenti' });
    expect(await within(documents).findByText('24 pagine · in lavorazione')).toBeInTheDocument();

    // useDocumentsByGame reads again every 3 s while a document is in processing and the band says so.
    expect(
      await within(documents).findByText('24 pagine · pronto', undefined, { timeout: 5000 })
    ).toBeInTheDocument();
    expect(m.getDocumentsByGame).toHaveBeenCalledTimes(2);
  });

  // #5315, decisione del 2026-12-13: l'elenco segue le risposte di chi guarda, come la fascia. Chi ha dichiarato il
  // possesso vede il PDF privato di un altro, che le sue risposte non leggono: la fascia dice «Regole da caricare», e
  // l'elenco non dice «pronto» e non toglie il caricamento.
  it('regole da caricare con un PDF che le tue risposte non leggono: l’elenco non dice «pronto» e offre «Carica PDF»', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(MISSING);
    m.getDocumentsByGame.mockResolvedValue([
      {
        id: '88888888-8888-4888-8888-888888888888',
        gameId: GAME_ID,
        fileName: 'Di un altro.pdf',
        filePath: 'pdfs/altro.pdf',
        fileSizeBytes: 1024,
        uploadedAt: '2026-12-01T10:00:00Z',
        processedAt: '2026-12-01T10:05:00Z',
        pageCount: 12,
        processingState: 'Ready',
        viewerAnswers: 'Never',
      },
    ]);
    renderPage();
    await screen.findByText('Regole da caricare');
    const documents = screen.getByRole('region', { name: 'Regole e documenti' });
    expect(
      await within(documents).findByText('12 pagine · non usato per le tue risposte')
    ).toBeInTheDocument();
    expect(within(documents).getByRole('link', { name: 'Carica PDF' })).toHaveAttribute(
      'href',
      `/library/${GAME_ID}/kb`
    );
  });

  it('regole pronte con un PDF che le tue risposte leggono: «pronto», e il caricamento resta in «Gestisci ›»', async () => {
    const m = await mocks();
    m.getDocumentsByGame.mockResolvedValue([
      {
        id: '66666666-6666-4666-8666-666666666666',
        gameId: GAME_ID,
        fileName: 'Regolamento.pdf',
        filePath: 'pdfs/regolamento.pdf',
        fileSizeBytes: 1024,
        uploadedAt: '2026-12-01T10:00:00Z',
        processedAt: '2026-12-01T10:05:00Z',
        pageCount: 24,
        processingState: 'Ready',
        viewerAnswers: 'Read',
      },
    ]);
    renderPage();
    await screen.findByText('Regole pronte');
    const documents = screen.getByRole('region', { name: 'Regole e documenti' });
    expect(await within(documents).findByText('24 pagine · pronto')).toBeInTheDocument();
    expect(within(documents).queryByRole('link', { name: 'Carica PDF' })).not.toBeInTheDocument();
  });

  it('nell’ultima partita l’utente è «Tu»', async () => {
    const m = await mocks();
    m.getGamePlaySummary.mockResolvedValue({
      active: null,
      lastCompleted: {
        id: SESSION_ID,
        completedAt: '2026-12-02T12:00:00Z',
        durationMinutes: 55,
        players: [
          { userId: ME.id, displayName: 'Aaron', isWinner: true },
          { userId: null, displayName: 'Giulia', isWinner: false },
        ],
      },
    });
    renderPage();
    const last = screen.getByRole('region', { name: 'Ultima partita' });
    expect(await within(last).findByText('Tu, Giulia · hai vinto tu')).toBeInTheDocument();
  });
});

describe('GamePage — ciò che la pagina rilegge quando si riapre', () => {
  function renderWith(queryClient: ReturnType<typeof makeQueryClient>, model = CATALOG) {
    return render(
      <QueryClientProvider client={queryClient}>
        <GamePage model={model} />
      </QueryClientProvider>
    );
  }

  function clientWithoutRetry() {
    const queryClient = makeQueryClient();
    const defaults = queryClient.getDefaultOptions();
    queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
    return queryClient;
  }

  // The catalog game uploads (and deletes) its PDFs on /library/[id]/kb, a sibling page: the game page unmounts and
  // mounts again. The app does not read again on mount by default (`refetchOnMount: false`).
  it('tornando dalla pagina dei documenti l’elenco si rilegge: il PDF caricato là c’è', async () => {
    const m = await mocks();
    const queryClient = clientWithoutRetry();
    const first = renderWith(queryClient);
    const documents = await screen.findByRole('region', { name: 'Regole e documenti' });
    expect(await within(documents).findByText('Nessun regolamento')).toBeInTheDocument();
    first.unmount();

    m.getDocumentsByGame.mockResolvedValue([
      {
        id: '77777777-7777-4777-8777-777777777777',
        gameId: GAME_ID,
        fileName: 'Regolamento.pdf',
        filePath: 'pdfs/regolamento.pdf',
        fileSizeBytes: 1024,
        uploadedAt: '2026-12-01T10:00:00Z',
        processedAt: null,
        pageCount: 24,
        processingState: 'Embedding',
      },
    ]);
    renderWith(queryClient);

    const again = await screen.findByRole('region', { name: 'Regole e documenti' });
    expect(await within(again).findByText('Regolamento.pdf')).toBeInTheDocument();
    expect(within(again).queryByText('Nessun regolamento')).not.toBeInTheDocument();
  });

  // A PDF that the answers do not read (another user's, after a declaration) can stay in a state that is not final:
  // the band has stopped asking, and so does the list.
  it('l’elenco non si rilegge a intervalli quando la fascia non dice «in preparazione»', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(MISSING);
    m.getDocumentsByGame.mockResolvedValue([
      {
        id: '88888888-8888-4888-8888-888888888888',
        gameId: GAME_ID,
        fileName: 'Di un altro.pdf',
        filePath: 'pdfs/altro.pdf',
        fileSizeBytes: 1024,
        uploadedAt: '2026-12-01T10:00:00Z',
        processedAt: null,
        pageCount: 12,
        processingState: 'Pending',
      },
    ]);
    renderPage();
    await screen.findByText('Regole da caricare');
    const documents = screen.getByRole('region', { name: 'Regole e documenti' });
    expect(await within(documents).findByText('Di un altro.pdf')).toBeInTheDocument();

    // The list polls every 3 s while it polls at all: past that, still one read.
    await act(async () => {
      await new Promise(resolve => setTimeout(resolve, 3_500));
    });
    expect(m.getDocumentsByGame).toHaveBeenCalledTimes(1);
  });

  it('quando la fascia smette di dire «in preparazione» l’elenco si rilegge subito', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(PROCESSING);
    const embedding = {
      id: '66666666-6666-4666-8666-666666666666',
      gameId: GAME_ID,
      fileName: 'Regolamento.pdf',
      filePath: 'pdfs/regolamento.pdf',
      fileSizeBytes: 1024,
      uploadedAt: '2026-12-01T10:00:00Z',
      processedAt: null,
      pageCount: 24,
      processingState: 'Embedding',
    };
    m.getDocumentsByGame
      .mockResolvedValueOnce([embedding])
      .mockResolvedValue([{ ...embedding, processingState: 'Ready' }]);
    const { queryClient } = renderPage();
    await screen.findByText('Regole in preparazione');
    const documents = screen.getByRole('region', { name: 'Regole e documenti' });
    expect(await within(documents).findByText('24 pagine · in lavorazione')).toBeInTheDocument();

    // What the polling of the rules status brings once the PDF is indexed: before the list's own next poll.
    act(() => {
      queryClient.setQueryData(gameRulesStatusKeys.byGame(GAME_ID), READY);
    });

    expect(await within(documents).findByText('24 pagine · pronto')).toBeInTheDocument();
  });

  // The summary in the cache may name a game that was completed on the live page meanwhile.
  it('«Partita in corso» e il segnapunti aspettano la lettura fatta con la pagina aperta, non la cache', async () => {
    const m = await mocks();
    const queryClient = clientWithoutRetry();
    const first = renderWith(queryClient);
    expect(await screen.findByRole('region', { name: 'Partita in corso' })).toBeInTheDocument();
    first.unmount();

    const summary = deferred<GamePlaySummaryDto>();
    m.getGamePlaySummary.mockReturnValue(summary.promise);
    renderWith(queryClient);

    await screen.findByRole('region', { name: 'Ultima partita' });
    expect(screen.queryByRole('region', { name: 'Partita in corso' })).not.toBeInTheDocument();
    expect(
      screen.queryByRole('link', { name: /Segnapunti della partita in corso/ })
    ).not.toBeInTheDocument();

    await act(async () => {
      summary.resolve({ active: null, lastCompleted: null });
    });

    expect(screen.queryByRole('region', { name: 'Partita in corso' })).not.toBeInTheDocument();
    expect(
      await within(screen.getByRole('region', { name: 'Strumenti' })).findByText(
        /Gli strumenti si usano durante una partita/
      )
    ).toBeInTheDocument();
  });

  it('una rilettura fallita non annuncia la partita in corso rimasta in cache', async () => {
    const m = await mocks();
    const queryClient = clientWithoutRetry();
    const first = renderWith(queryClient);
    expect(await screen.findByRole('region', { name: 'Partita in corso' })).toBeInTheDocument();
    first.unmount();

    m.getGamePlaySummary.mockRejectedValue(
      new ServerError({
        message: 'Internal server error',
        endpoint: '/api/v1/live-sessions/game-summary',
      })
    );
    renderWith(queryClient);

    const tools = await screen.findByRole('region', { name: 'Strumenti' });
    expect(
      await within(tools).findByText(
        'Non è stato possibile leggere la partita in corso.',
        undefined,
        {
          timeout: 4000,
        }
      )
    ).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Partita in corso' })).not.toBeInTheDocument();
  });
});
