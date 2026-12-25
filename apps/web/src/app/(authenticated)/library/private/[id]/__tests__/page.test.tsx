/**
 * @vitest-environment jsdom
 *
 * `/library/private/[id]` — la pagina di un gioco privato (#5315, tappa 2 di #5297, task C4 del piano).
 *
 * La rotta vera sopra React Query vero (`makeQueryClient`, i default dell'app) e il client finto (`@/lib/api`), che
 * risponde come il server: un 404 è un `NotFoundError`, il gioco privato di un altro utente un `ForbiddenError`.
 *
 * - La stessa pagina del gioco del catalogo (`GamePage`), nella fascia Terracotta di un gioco privato senza copertina,
 *   in un solo montaggio.
 * - «Gioca adesso» anche senza PDF (prima la checklist di attivazione lo bloccava); il caricamento del PDF nella
 *   sezione «Regole e documenti».
 * - `?play=1` apre il foglio «Chi gioca?» e poi esce dall'indirizzo, col foglio che resta aperto.
 * - Un 404, o il gioco di un altro utente, dice «non trovato»; un guasto «Riprova». Un «non trovato» in cache si rilegge.
 * - Il titolo del documento dice ciò che dice la pagina, come in `/library/[gameId]` (WCAG 2.4.2).
 */

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { IntlProvider } from 'react-intl';
import {
  beforeEach,
  describe,
  expect,
  it,
  onTestFinished,
  vi,
  type Mock,
  type MockInstance,
} from 'vitest';

import { libraryKeys } from '@/hooks/queries/useLibrary';
import { ForbiddenError, NetworkError, NotFoundError, ServerError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';
import { t } from '@/test-utils/test-i18n';

import PrivateGamePage from '../page';

/** The titles of the document the page sets, in the language of the app. */
const TITLE_MESSAGES = Object.fromEntries(
  ['format', 'loading', 'error', 'notFound'].map(state => {
    const key = `pages.library.gameDetail.documentTitle.${state}`;
    return [key, t(key, 'it')];
  })
);

const ID = '55555555-5555-4555-8555-555555555555';
const ENDPOINT = `/api/v1/private-games/${ID}`;
const ME = {
  id: '11111111-1111-4111-8111-111111111111',
  email: 'aaron@example.com',
  displayName: 'Aaron',
  role: 'user',
};

const router = vi.hoisted(() => ({
  replace: vi.fn(),
  push: vi.fn(),
  refresh: vi.fn(),
  back: vi.fn(),
  prefetch: vi.fn(),
}));
const search = vi.hoisted(() => ({ params: new URLSearchParams() }));

vi.mock('next/navigation', () => ({
  useParams: () => ({ id: ID }),
  useRouter: () => router,
  useSearchParams: () => search.params,
  usePathname: () => `/library/private/${ID}`,
}));

vi.mock('@/actions/auth', () => ({ getCurrentUser: vi.fn() }));

vi.mock('@/components/layout/Toast', () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn(), loading: vi.fn() },
}));

vi.mock('@/lib/api', () => ({
  api: {
    library: { getPrivateGame: vi.fn() },
    knowledgeBase: { getEmbeddingStatus: vi.fn() },
    liveSessions: {
      getGamePlaySummary: vi.fn(),
      getRecentCompanions: vi.fn(),
      createSession: vi.fn(),
    },
    chat: { getThreadsByGame: vi.fn() },
    documents: { getDocumentsByGame: vi.fn() },
    gameToolkit: { getToolkitScoringByGame: vi.fn(), getToolkitScoringByPrivateGame: vi.fn() },
    sessions: { getQuota: vi.fn() },
    pdf: { uploadPdf: vi.fn() },
  },
}));

const PRIVATE_GAME = {
  id: ID,
  ownerId: ME.id,
  source: 'Manual',
  bggId: null,
  title: 'Il gioco di Marco',
  minPlayers: 2,
  maxPlayers: 6,
  playingTimeMinutes: 45,
  description: 'Un gioco di carte fatto in casa.',
  imageUrl: null,
  thumbnailUrl: null,
  createdAt: '2026-12-01T10:00:00Z',
  // The server's tint for a private game, which has no cover.
  tint: 'Terracotta',
};

/** Nothing uploaded: no document, the rules to be uploaded. */
const NO_RULES = {
  status: 'Pending',
  progress: 0,
  totalChunks: 0,
  processedChunks: 0,
  indexedDocumentCount: 0,
  readinessErrorCode: null,
};

async function getPrivateGame(): Promise<Mock> {
  const { api } = await import('@/lib/api');
  return api.library.getPrivateGame as Mock;
}

function newQueryClient(): QueryClient {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
  return queryClient;
}

function renderPage(queryClient: QueryClient = newQueryClient()) {
  const page = () => (
    <QueryClientProvider client={queryClient}>
      <IntlProvider locale="it" messages={TITLE_MESSAGES}>
        <PrivateGamePage />
      </IntlProvider>
    </QueryClientProvider>
  );
  const { rerender, unmount } = render(page());
  // A new address (`useSearchParams` reads `search.params`) without a new page: what `history.replaceState` does in
  // Next.
  return { queryClient, unmount, rerenderAt: () => rerender(page()) };
}

function title(): Promise<HTMLElement> {
  return screen.findByRole('heading', { level: 1, name: 'Il gioco di Marco' });
}

/**
 * The page is opened at `/library/private/[id]?<query>`: the address bar, and `useSearchParams`, which these tests
 * serve from `search.params`. Returns every change of the address the page makes from then on.
 */
function arriveAt(query: string): MockInstance<History['replaceState']> {
  search.params = new URLSearchParams(query);
  window.history.replaceState(null, '', `/library/private/${ID}${query ? `?${query}` : ''}`);
  const replaceState = vi.spyOn(window.history, 'replaceState');
  onTestFinished(() => replaceState.mockRestore());
  return replaceState;
}

/** The address as the page has left it. */
function address(): string {
  return `${window.location.pathname}${window.location.search}`;
}

beforeEach(async () => {
  vi.clearAllMocks();
  search.params = new URLSearchParams();
  document.title = 'MeepleAI';
  const { api } = await import('@/lib/api');
  const { getCurrentUser } = await import('@/actions/auth');
  (getCurrentUser as unknown as Mock).mockResolvedValue({ success: true, user: ME });
  (api.library.getPrivateGame as Mock).mockResolvedValue(PRIVATE_GAME);
  (api.knowledgeBase.getEmbeddingStatus as Mock).mockResolvedValue(NO_RULES);
  (api.liveSessions.getGamePlaySummary as Mock).mockResolvedValue({
    active: null,
    lastCompleted: null,
  });
  (api.liveSessions.getRecentCompanions as Mock).mockResolvedValue([]);
  (api.chat.getThreadsByGame as Mock).mockResolvedValue([]);
  (api.documents.getDocumentsByGame as Mock).mockResolvedValue([]);
  (api.gameToolkit.getToolkitScoringByGame as Mock).mockResolvedValue([]);
  (api.gameToolkit.getToolkitScoringByPrivateGame as Mock).mockResolvedValue([]);
});

describe('/library/private/[id] — la pagina del gioco privato', () => {
  it('is the game page, in the Terracotta band of a private game', async () => {
    renderPage();

    await title();
    const band = screen.getByRole('banner', { name: 'Il gioco di Marco' });
    expect(band).toHaveAttribute('data-tint', 'Terracotta');
    expect(within(band).getByText('gioco privato · 2–6 giocatori · 45 min')).toBeInTheDocument();
    expect(within(band).getByTestId('game-band-cover-placeholder')).toBeInTheDocument();
  });

  it('mounts the page once: one title, one «Gioca adesso», at every width', async () => {
    renderPage();

    await title();
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
    expect(screen.getAllByRole('button', { name: /Gioca adesso/ })).toHaveLength(1);
  });

  it('reads the summary of the private game, not of a catalog game', async () => {
    const { api } = await import('@/lib/api');
    renderPage();

    await title();
    await waitFor(() =>
      expect(api.liveSessions.getGamePlaySummary).toHaveBeenCalledWith({ privateGameId: ID })
    );
  });

  it('«Gioca adesso» works without a PDF: it opens the sheet «Chi gioca?»', async () => {
    renderPage();

    await title();
    expect(await screen.findByText('Regole da caricare')).toBeInTheDocument();
    const play = screen.getByRole('button', { name: /Gioca adesso/ });
    expect(play).toBeEnabled();

    fireEvent.click(play);
    expect(
      await screen.findByRole('dialog', { name: 'Chi gioca a Il gioco di Marco?' })
    ).toBeInTheDocument();
  });

  it('uploads the PDF in its documents section, as a PDF of the private game', async () => {
    const { api } = await import('@/lib/api');
    (api.pdf.uploadPdf as Mock).mockResolvedValue({ documentId: 'doc-1', fileName: 'regole.pdf' });
    renderPage();

    await title();
    const documents = screen.getByRole('region', { name: 'Regole e documenti' });
    expect(within(documents).queryByRole('link')).not.toBeInTheDocument();

    fireEvent.click(within(documents).getByRole('button', { name: 'Carica PDF' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Confermo e carico' }));
    const file = new File(['%PDF-1.4'], 'regole.pdf', { type: 'application/pdf' });
    fireEvent.change(screen.getByLabelText('PDF del regolamento'), { target: { files: [file] } });

    await waitFor(() =>
      expect(api.pdf.uploadPdf).toHaveBeenCalledWith(ID, file, expect.any(Function), {
        isPrivateGame: true,
      })
    );
  });

  it('has no house rules, and «Strumenti» goes to the setup of its toolkit', async () => {
    renderPage();

    await title();
    expect(screen.queryByRole('region', { name: 'Regole della casa' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Configura il toolkit/ })).toHaveAttribute(
      'href',
      `/library/private/${ID}/toolkit/configure`
    );
  });
});

describe('/library/private/[id] — ?play=1', () => {
  it('opens the sheet «Chi gioca?» on arrival', async () => {
    arriveAt('play=1');
    renderPage();

    expect(
      await screen.findByRole('dialog', { name: 'Chi gioca a Il gioco di Marco?' })
    ).toBeInTheDocument();
  });

  it('then takes play out of the address, so that a reload or the back button does not open it again', async () => {
    arriveAt('play=1');
    renderPage();

    await screen.findByRole('dialog', { name: 'Chi gioca a Il gioco di Marco?' });
    expect(address()).toBe(`/library/private/${ID}`);
  });

  // #5573: `router.replace` changes the address only once the server has sent the page again, and under load that
  // took seconds, in which a reload opened the sheet again. The page is already on screen: only the address changes.
  it('takes play out without asking the server for the page again', async () => {
    const replaceState = arriveAt('play=1');
    renderPage();

    await screen.findByRole('dialog', { name: 'Chi gioca a Il gioco di Marco?' });
    expect(replaceState).toHaveBeenCalledTimes(1);
    expect(router.replace).not.toHaveBeenCalled();
    expect(router.push).not.toHaveBeenCalled();
  });

  it('the sheet stays open once play has left the address', async () => {
    const replaceState = arriveAt('play=1');
    const { rerenderAt } = renderPage();

    await screen.findByRole('dialog', { name: 'Chi gioca a Il gioco di Marco?' });
    // What Next does after `history.replaceState`: `useSearchParams` reads the new address, and the page stays.
    search.params = new URLSearchParams();
    rerenderAt();

    expect(
      screen.getByRole('dialog', { name: 'Chi gioca a Il gioco di Marco?' })
    ).toBeInTheDocument();
    expect(replaceState).toHaveBeenCalledTimes(1);
  });

  it('keeps the other parameters of the address', async () => {
    arriveAt('play=1&from=home');
    renderPage();

    await screen.findByRole('dialog', { name: 'Chi gioca a Il gioco di Marco?' });
    expect(address()).toBe(`/library/private/${ID}?from=home`);
  });

  it('without play the sheet stays closed and the address stays as it is', async () => {
    const replaceState = arriveAt('');
    renderPage();

    await title();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(replaceState).not.toHaveBeenCalled();
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('only play=1 opens the sheet: ?play=0 leaves it closed and the address as it is', async () => {
    const replaceState = arriveAt('play=0');
    renderPage();

    await title();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(address()).toBe(`/library/private/${ID}?play=0`);
    expect(replaceState).not.toHaveBeenCalled();
    expect(router.replace).not.toHaveBeenCalled();
  });

  // The gamebook keeps its own view on /library/[gameId] from any source (libraryGameRoute), as /games/[id] already
  // sends it there (C5): the private page does not mount the game page for it. No cycle: /library/[gameId] keeps it.
  // Arrived with ?play=1 (/sessions/new?gameId= of a private gamebook): one replace, to the gamebook, not a second one
  // that only takes `play` out of the private address.
  it('a private gamebook goes to its own view on /library/[id], and the game page is not mounted', async () => {
    const replaceState = arriveAt('play=1');
    (await getPrivateGame()).mockResolvedValue({ ...PRIVATE_GAME, title: 'Nanolith' });
    renderPage();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/${ID}`));
    expect(router.replace).toHaveBeenCalledTimes(1);
    expect(replaceState).not.toHaveBeenCalled();
    expect(screen.queryByRole('heading', { level: 1, name: 'Nanolith' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Gioca adesso/ })).not.toBeInTheDocument();
  });

  it('on a game that is not there the address stays as it is', async () => {
    const replaceState = arriveAt('play=1');
    (await getPrivateGame()).mockRejectedValue(
      new NotFoundError({ message: 'HTTP 404', endpoint: ENDPOINT })
    );
    renderPage();

    await screen.findByRole('heading', { level: 1, name: 'Gioco non trovato' });
    expect(address()).toBe(`/library/private/${ID}?play=1`);
    expect(replaceState).not.toHaveBeenCalled();
    expect(router.replace).not.toHaveBeenCalled();
  });
});

describe('/library/private/[id] — un gioco che non si mostra', () => {
  // The hub of /library does not list private games: the way back is their own list.
  it('a 404 says «not found», with the way back to the private games', async () => {
    (await getPrivateGame()).mockRejectedValue(
      new NotFoundError({ message: 'HTTP 404', endpoint: ENDPOINT })
    );
    renderPage();

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Gioco non trovato' })
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Torna ai giochi privati/ })).toHaveAttribute(
      'href',
      '/library/private'
    );
    expect(screen.queryByRole('link', { name: /Torna alla libreria/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Riprova' })).not.toBeInTheDocument();
  });

  it('the private game of another user (403) says «not found» too, not that something broke', async () => {
    (await getPrivateGame()).mockRejectedValue(
      new ForbiddenError({ message: 'HTTP 403', endpoint: ENDPOINT })
    );
    renderPage();

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Gioco non trovato' })
    ).toBeInTheDocument();
    expect(screen.queryByRole('banner')).not.toBeInTheDocument();
  });

  it('a fault is not «not found»: the game did not load; «Riprova» reads again', async () => {
    const read = await getPrivateGame();
    read.mockRejectedValueOnce(new ServerError({ message: 'HTTP 500', endpoint: ENDPOINT }));
    renderPage();

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Il gioco non si è caricato' })
    ).toBeInTheDocument();
    expect(screen.queryByText('Gioco non trovato')).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Torna ai giochi privati/ })).toHaveAttribute(
      'href',
      '/library/private'
    );

    fireEvent.click(screen.getByRole('button', { name: 'Riprova' }));
    expect(await title()).toBeInTheDocument();
  });

  it('the network failed: the game did not load', async () => {
    (await getPrivateGame()).mockRejectedValue(
      new NetworkError({ message: 'Failed to fetch', endpoint: ENDPOINT })
    );
    renderPage();

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Il gioco non si è caricato' })
    ).toBeInTheDocument();
  });

  it('a «not found» left in the cache by an earlier visit is read again before the page says it', async () => {
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.privateGame(ID), null);
    const read = await getPrivateGame();
    renderPage(queryClient);

    expect(await title()).toBeInTheDocument();
    expect(read).toHaveBeenCalledTimes(1);
    expect(screen.queryByText('Gioco non trovato')).not.toBeInTheDocument();
  });

  it('while that «not found» is read again the page is loading: it says nothing yet', async () => {
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.privateGame(ID), null);
    let answer!: (game: typeof PRIVATE_GAME) => void;
    const read = await getPrivateGame();
    read.mockReturnValue(
      new Promise(resolve => {
        answer = resolve;
      })
    );
    renderPage(queryClient);

    await waitFor(() => expect(read).toHaveBeenCalledTimes(1));
    expect(screen.getByText('Caricamento del gioco…')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { level: 1 })).not.toBeInTheDocument();

    await act(async () => {
      answer(PRIVATE_GAME);
    });
    expect(await title()).toBeInTheDocument();
  });

  it('a «not found» in the cache whose rereading fails says the game did not load, not «not found»', async () => {
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.privateGame(ID), null);
    const read = await getPrivateGame();
    read.mockRejectedValueOnce(new ServerError({ message: 'HTTP 500', endpoint: ENDPOINT }));
    renderPage(queryClient);

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Il gioco non si è caricato' })
    ).toBeInTheDocument();
    expect(screen.queryByText('Gioco non trovato')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Riprova' }));
    expect(await title()).toBeInTheDocument();
  });

  it('a rereading that fails keeps the game on the page', async () => {
    const read = await getPrivateGame();
    const { queryClient } = renderPage();
    await title();

    read.mockRejectedValue(new ServerError({ message: 'HTTP 500', endpoint: ENDPOINT }));
    await act(async () => {
      await queryClient.refetchQueries({ queryKey: libraryKeys.privateGame(ID) });
    });

    expect(
      screen.getByRole('heading', { level: 1, name: 'Il gioco di Marco' })
    ).toBeInTheDocument();
    expect(screen.queryByText('Il gioco non si è caricato')).not.toBeInTheDocument();
  });
});

describe('/library/private/[id] — il titolo del documento', () => {
  it('names the game, as the page of a catalog game does', async () => {
    renderPage();

    await title();
    expect(document.title).toBe('Il gioco di Marco · MeepleAI');
  });

  it('says the game is loading while it is read', async () => {
    (await getPrivateGame()).mockReturnValue(new Promise(() => {}));
    renderPage();

    await waitFor(() => expect(document.title).toBe('Caricamento gioco — MeepleAI'));
  });

  it('says «not found» on a 404', async () => {
    (await getPrivateGame()).mockRejectedValue(
      new NotFoundError({ message: 'HTTP 404', endpoint: ENDPOINT })
    );
    renderPage();

    await screen.findByRole('heading', { level: 1, name: 'Gioco non trovato' });
    expect(document.title).toBe('Gioco non trovato — MeepleAI');
  });

  it('says the game did not load on a fault, also over a «not found» left in the cache', async () => {
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.privateGame(ID), null);
    (await getPrivateGame()).mockRejectedValue(
      new ServerError({ message: 'HTTP 500', endpoint: ENDPOINT })
    );
    renderPage(queryClient);

    await screen.findByRole('heading', { level: 1, name: 'Il gioco non si è caricato' });
    expect(document.title).toBe('Il gioco non si è caricato — MeepleAI');
  });

  // On a client navigation Next can mount the `<title>` of the route's metadata again after the page's effects, before
  // the other titles (React's `head.insertBefore(title, head.querySelector('head > title'))`): the tab shows the first.
  it('keeps the title of the game over the <title> of the metadata mounted after it', async () => {
    renderPage();
    await title();
    const metadata = document.createElement('title');
    metadata.textContent = 'MeepleAI - AI-Powered Board Game Rules Assistant';

    document.head.insertBefore(metadata, document.head.querySelector('title'));

    try {
      await waitFor(() => expect(document.title).toBe('Il gioco di Marco · MeepleAI'));
    } finally {
      metadata.remove();
    }
  });

  it('gives the title back when the page goes away', async () => {
    const { unmount } = renderPage();
    await title();

    unmount();

    expect(document.title).toBe('MeepleAI');
  });
});
