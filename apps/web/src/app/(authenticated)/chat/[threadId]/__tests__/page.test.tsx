/**
 * `/chat/[threadId]` — un indirizzo vecchio (#5367, tappa 3 di #5297, compito D5; D8, D-2 del piano).
 *
 * Era la pagina di un thread. Ora un thread si legge nella chat del suo gioco: la pagina legge il thread e porta lì con
 * `?thread=`, alla rotta del catalogo o a quella privata. Un thread senza gioco va a «Le tue conversazioni». Un thread
 * che non c'è più (404) o di un altro utente (403) lo dice, senza ritentare e senza portare altrove; un guasto offre
 * «Riprova».
 *
 * La rotta vera sopra React Query vero (`makeQueryClient`, i default dell'app: una lettura fallita si chiede una volta
 * in più) e il client finto (`@/lib/api`), che risponde come il server. I test di un guasto non aspettano il secondo
 * reale prima del nuovo tentativo (`retryOnTheSpot`): l'attesa vera sarebbe un margine che la suite, crescendo, consuma
 * (#3601).
 */

import { Suspense } from 'react';

import { QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { chatThreadKeys } from '@/hooks/queries/chatThreadKeys';
import { ForbiddenError, NotFoundError, ServerError } from '@/lib/api/core/errors';
import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import ChatThreadRedirectPage from '../page';

const router = vi.hoisted(() => ({
  replace: vi.fn(),
  push: vi.fn(),
  refresh: vi.fn(),
  back: vi.fn(),
  prefetch: vi.fn(),
}));
vi.mock('next/navigation', () => ({ useRouter: () => router }));

const getThreadById = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { chat: { getThreadById } } }));

const THREAD_ID = 't1';
const ENDPOINT = `/api/v1/chat-threads/${THREAD_ID}`;

function thread(extra: Partial<ChatThreadDto> = {}): ChatThreadDto {
  return {
    id: THREAD_ID,
    gameId: 'g1',
    privateGameId: null,
    title: null,
    createdAt: '2026-12-01T10:00:00Z',
    lastMessageAt: '2026-12-13T10:00:00Z',
    messageCount: 0,
    messages: [],
    ...extra,
  };
}

/** I default dell'app, col nuovo tentativo di una lettura fallita subito invece che dopo un secondo. */
function retryOnTheSpot() {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retryDelay: 0 } });
  return queryClient;
}

/**
 * `use(params)` sospende la pagina finché la promessa non si risolve: il render va atteso dentro `act`, altrimenti
 * React non riprende la pagina sospesa e il test vede solo il fallback.
 */
async function renderPage(queryClient = makeQueryClient()) {
  await act(async () => {
    render(
      <QueryClientProvider client={queryClient}>
        <Suspense fallback={null}>
          <ChatThreadRedirectPage params={Promise.resolve({ threadId: THREAD_ID })} />
        </Suspense>
      </QueryClientProvider>
    );
  });
  return queryClient;
}

beforeEach(() => {
  // Non solo le chiamate: una risposta «once» che un test non ha usato risponderebbe al test dopo.
  vi.resetAllMocks();
});

describe('/chat/[threadId] — il thread si apre nella chat del suo gioco', () => {
  it('thread di un gioco del catalogo: replace verso la chat col thread', async () => {
    const read = thread();
    getThreadById.mockResolvedValue(read);

    const queryClient = await renderPage();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith('/library/g1/agent?thread=t1'));
    expect(router.replace).toHaveBeenCalledTimes(1);
    expect(router.push).not.toHaveBeenCalled();
    expect(getThreadById).toHaveBeenCalledWith(THREAD_ID);
    // La stessa cache della chat: arrivata lì, la chat ha già il thread da mostrare mentre lo rilegge.
    expect(queryClient.getQueryData(chatThreadKeys.detail(THREAD_ID))).toBe(read);
  });

  it('thread di un gioco privato: la rotta privata', async () => {
    getThreadById.mockResolvedValue(thread({ gameId: 'p1', privateGameId: 'p1' }));

    await renderPage();

    await waitFor(() =>
      expect(router.replace).toHaveBeenCalledWith('/library/private/p1/agent?thread=t1')
    );
    expect(router.replace).toHaveBeenCalledTimes(1);
  });

  it("thread senza gioco: replace('/chat')", async () => {
    getThreadById.mockResolvedValue(thread({ gameId: null, privateGameId: null }));

    await renderPage();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith('/chat'));
    expect(router.replace).toHaveBeenCalledTimes(1);
  });
});

describe('/chat/[threadId] — quando il thread non si apre', () => {
  it('404: «Questa conversazione non c’è più» e il link «Le tue conversazioni» → /chat; nessun replace, nessun nuovo tentativo', async () => {
    getThreadById.mockRejectedValue(new NotFoundError({ message: 'HTTP 404', endpoint: ENDPOINT }));

    await renderPage();

    expect(
      await screen.findByRole('heading', { name: 'Questa conversazione non c’è più' })
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Le tue conversazioni' })).toHaveAttribute(
      'href',
      '/chat'
    );
    // L'errore arriva solo a tentativi finiti: una lettura sola, quando arriva, vuol dire nessun nuovo tentativo.
    expect(getThreadById).toHaveBeenCalledTimes(1);
    expect(router.replace).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: /Riprova/ })).not.toBeInTheDocument();
  });

  it('403 (thread di un altro): lo stesso messaggio, nessun replace', async () => {
    getThreadById.mockRejectedValue(
      new ForbiddenError({ message: 'HTTP 403', endpoint: ENDPOINT })
    );

    await renderPage();

    expect(
      await screen.findByRole('heading', { name: 'Questa conversazione non c’è più' })
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Le tue conversazioni' })).toHaveAttribute(
      'href',
      '/chat'
    );
    expect(getThreadById).toHaveBeenCalledTimes(1);
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('guasto: «Non è stato possibile aprire la conversazione.» e «Riprova» che rilegge', async () => {
    const fault = () => new ServerError({ message: 'HTTP 500', endpoint: ENDPOINT });
    getThreadById
      .mockRejectedValueOnce(fault())
      .mockRejectedValueOnce(fault())
      .mockResolvedValue(thread());

    await renderPage(retryOnTheSpot());

    expect(
      await screen.findByText('Non è stato possibile aprire la conversazione.', undefined, {
        timeout: 3000,
      })
    ).toBeInTheDocument();
    // La prima lettura e un nuovo tentativo.
    expect(getThreadById).toHaveBeenCalledTimes(2);
    expect(router.replace).not.toHaveBeenCalled();
    expect(screen.queryByRole('heading', { name: 'Questa conversazione non c’è più' })).toBeNull();

    // La pagina ha il suo titolo anche nel guasto: un h1, letto da chi naviga per titoli.
    expect(
      screen.getByRole('heading', { level: 1, name: 'Apertura della conversazione' })
    ).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: /Riprova/ }));

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith('/library/g1/agent?thread=t1'));
    expect(getThreadById).toHaveBeenCalledTimes(3);
  });

  it('un 401 (il client risponde null) è un guasto, non una conversazione sparita', async () => {
    getThreadById.mockResolvedValue(null);

    await renderPage(retryOnTheSpot());

    expect(
      await screen.findByText('Non è stato possibile aprire la conversazione.', undefined, {
        timeout: 3000,
      })
    ).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('mentre legge: lo stato di caricamento con aria-busy', async () => {
    getThreadById.mockReturnValue(new Promise(() => {}));

    await renderPage();

    expect(await screen.findByRole('status')).toHaveTextContent(/Caricamento/);
    expect(screen.getByRole('status').closest('[aria-busy="true"]')).not.toBeNull();
    expect(router.replace).not.toHaveBeenCalled();
    // Il titolo della pagina, e solo quello: la conversazione non è ancora «sparita».
    expect(screen.getAllByRole('heading')).toEqual([
      screen.getByRole('heading', { level: 1, name: 'Apertura della conversazione' }),
    ]);
  });
});
