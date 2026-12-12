/**
 * @vitest-environment jsdom
 *
 * GamePage — la pagina del gioco (#5315, tappa 2 di #5297): la fascia con i due pulsanti, poi le sezioni nell'ordine
 * del mockup (page-game-and-who-plays.html, state-01-default e state-04-private). La pagina vera sopra il client finto
 * (`@/lib/api`) e l'utente finto (`@/actions/auth`, la fonte di `useCurrentUser`).
 *
 * «Gioca adesso» apre il foglio «Chi gioca?». «Chiedi alle regole» fa una cosa diversa per ogni stato delle regole
 * (decisione 9 del piano): pronte → la chat; in preparazione → un avviso; da caricare → il caricamento; bloccate → la
 * dichiarazione di possesso. Finché lo stato non è noto (prima lettura, o un guasto che non è il 404) apre la chat, che
 * la prontezza la controlla da sé.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { gameRulesStatusKeys } from '@/hooks/queries/useGameRulesStatus';
import { NotFoundError, ServerError } from '@/lib/api/core/errors';
import type { GamePlaySummaryDto } from '@/lib/api/schemas/live-sessions.schemas';
import type { KnowledgeBaseStatus } from '@/lib/api/schemas/knowledge-base.schemas';
import { OwnershipResultSchema, type OwnershipResult } from '@/lib/api/schemas/ownership.schemas';
import { makeQueryClient } from '@/lib/queryClient';
import { useChatPanelStore } from '@/lib/stores/chat-panel-store';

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
  canDeclareOwnership: true,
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
    chat: null,
    upload: null,
    documents: null,
    catalog: null,
    toolkitSetup: `/library/private/${PRIVATE_ID}/toolkit/configure`,
  },
  cover: null,
  canDeclareOwnership: false,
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

beforeEach(async () => {
  vi.clearAllMocks();
  useChatPanelStore.setState({ isOpen: false, gameContext: null });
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

  it('regole pronte, gioco privato: il pannello della chat sul gioco', async () => {
    renderPage(PRIVATE);
    await screen.findByText('Regole pronte');
    fireEvent.click(askButton());
    const { isOpen, gameContext } = useChatPanelStore.getState();
    expect(isOpen).toBe(true);
    expect(gameContext).toMatchObject({ id: PRIVATE_ID, name: 'Il gioco di Marco' });
    expect(push).not.toHaveBeenCalled();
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
    expect(useChatPanelStore.getState().isOpen).toBe(false);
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

  it('regole da caricare, gioco del catalogo: la pagina dei documenti', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(MISSING);
    renderPage();
    await screen.findByText('Regole da caricare');
    fireEvent.click(askButton());
    expect(push).toHaveBeenCalledWith(`/library/${GAME_ID}/kb`);
  });

  it('regole da caricare, gioco privato: il caricamento nella sezione dei documenti', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockResolvedValue(MISSING);
    renderPage(PRIVATE);
    await screen.findByText('Regole da caricare');
    fireEvent.click(askButton());
    const documents = screen.getByRole('region', { name: 'Regole e documenti' });
    expect(within(documents).getByRole('button', { name: 'Carica PDF' })).toHaveFocus();
    expect(push).not.toHaveBeenCalled();
  });

  it('regole bloccate: la dichiarazione di possesso, poi lo stato delle regole riletto', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockRejectedValueOnce(locked()).mockResolvedValue(READY);
    m.declareOwnership.mockResolvedValue(ownership(2));
    renderPage();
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
    expect(push).not.toHaveBeenCalled();
  });

  it('regole bloccate senza manuale caricato: lo dice', async () => {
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
        "Possesso dichiarato. Per Wingspan non c'è ancora un manuale caricato: finché non ne viene caricato uno, le risposte non potranno citare il regolamento."
      )
    );
  });

  it('regole bloccate per un gioco nella lista dei desideri: lo dice, senza offrire una dichiarazione che il server rifiuta', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockRejectedValue(locked());
    renderPage({ ...CATALOG, canDeclareOwnership: false });
    await screen.findByText('Regole: dichiara di avere il gioco');

    fireEvent.click(askButton());

    expect(screen.getByText('Le regole sono di chi ha il gioco')).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(push).not.toHaveBeenCalled();
  });

  it('stato non ancora noto: nessuna pastiglia, e il pulsante apre la chat', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockReturnValue(new Promise(() => {}));
    renderPage();

    expect(screen.getByTestId('game-band-rules-pending')).toBeInTheDocument();
    fireEvent.click(askButton());

    expect(push).toHaveBeenCalledWith(`/library/${GAME_ID}/agent`);
  });

  it('un guasto sullo stato (500): nessuna pastiglia, e il pulsante apre la chat', async () => {
    const m = await mocks();
    m.getEmbeddingStatus.mockRejectedValue(
      new ServerError({
        message: 'Internal server error',
        endpoint: `/api/v1/knowledge-base/${GAME_ID}/status`,
      })
    );
    renderPage();
    // The hook asks a fault once more before giving up (useGameRulesStatus).
    await waitFor(() => expect(m.getEmbeddingStatus).toHaveBeenCalledTimes(2), { timeout: 4000 });

    fireEvent.click(askButton());

    expect(screen.getByTestId('game-band-rules-pending')).toBeInTheDocument();
    expect(push).toHaveBeenCalledWith(`/library/${GAME_ID}/agent`);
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
