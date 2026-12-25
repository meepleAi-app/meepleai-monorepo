/**
 * @vitest-environment jsdom
 *
 * LiveSessionBar — la barra della partita in corso, in cima a ogni pagina della shell (#5464, tappa 4 di #5297).
 * Mockup approvato: admin-mockups/design_files/page-library-home-and-nav.html, state-03-live-bar.
 *
 * La barra vera sopra il client finto (`@/lib/api`) e un `QueryClient` con i default dell'app (`makeQueryClient`:
 * `refetchOnMount: false`, che un `new QueryClient()` nudo non ha).
 */

import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { type ReactElement } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { inProgressLiveSessionKey } from '@/hooks/queries/useInProgressLiveSession';
import type { InProgressLiveSession } from '@/lib/api/schemas/in-progress-live-session.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { LiveSessionBar } from '../LiveSessionBar';

let mockPathname = '/library';
vi.mock('next/navigation', () => ({ usePathname: () => mockPathname }));

const getInProgress = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { liveSessions: { getInProgress } } }));

// The SLO beacon `SafeImg` fires for a blocked BGG cover (ADR-059 §5): recorded here, so its POST to
// /api/metrics/bgg-attempt never leaves the process (#5548).
const reportBggAttempt = vi.hoisted(() => vi.fn());
vi.mock('@/lib/images/bgg-attempt-beacon', () => ({ reportBggAttempt }));

const NOW = new Date('2026-12-20T20:00:00.000Z');
const MIN = 60_000;
const minutesAgo = (minutes: number): string =>
  new Date(NOW.getTime() - minutes * MIN).toISOString();

function session(overrides: Partial<InProgressLiveSession> = {}): InProgressLiveSession {
  return {
    id: 's1',
    status: 'InProgress',
    startedAt: minutesAgo(45),
    pausedAt: null,
    playerCount: 3,
    game: {
      id: 'g1',
      isPrivate: false,
      title: 'Wingspan',
      tint: 'Bosco',
      coverUrl: 'https://cdn.example.com/wingspan.jpg',
    },
    ...overrides,
  };
}

function renderBar(): { queryClient: QueryClient; ui: ReactElement; unmount: () => void } {
  const queryClient = makeQueryClient();
  // A failed read is tried once more; without this the retry waits a second of real time.
  queryClient.setQueryDefaults(inProgressLiveSessionKey, { retryDelay: 0 });
  const ui = (
    <QueryClientProvider client={queryClient}>
      <LiveSessionBar />
    </QueryClientProvider>
  );
  const { unmount } = render(ui);
  return { queryClient, ui, unmount };
}

/** The read has been answered and React has drawn what it says: «nothing» is then a decision, not a wait. */
async function settled(): Promise<void> {
  await waitFor(() => expect(getInProgress).toHaveBeenCalled());
  await act(async () => {
    await Promise.resolve();
  });
}

/**
 * Una rilettura da fuori (`refetchQueries`): React Query avvisa chi osserva con un `setTimeout(0)`, quindi basta il
 * microtask di `act` per aggiornare la cache ma non per ridisegnare. Si lascia girare anche quel giro.
 */
async function refetchAndRedraw(queryClient: QueryClient): Promise<void> {
  await act(async () => {
    await queryClient.refetchQueries({ queryKey: inProgressLiveSessionKey });
    await new Promise<void>(resolve => setTimeout(resolve, 0));
  });
}

const bar = (): HTMLElement | null =>
  screen.queryByRole('complementary', { name: 'Partita in corso' });

beforeEach(() => {
  mockPathname = '/library';
  getInProgress.mockReset();
  reportBggAttempt.mockClear();
});

afterEach(() => {
  vi.useRealTimers();
});

describe('LiveSessionBar — cosa mostra', () => {
  it('il titolo, il testo e «Riprendi» che porta alla pagina live', async () => {
    getInProgress.mockResolvedValue(session());
    vi.useFakeTimers({ shouldAdvanceTime: true });
    vi.setSystemTime(NOW);

    renderBar();

    const region = await screen.findByRole('complementary', { name: 'Partita in corso' });
    expect(region).toHaveTextContent('Wingspan');
    expect(region).toHaveTextContent('In corso da 45 min · 3 giocatori');
    expect(screen.getByRole('link', { name: /Riprendi/ })).toHaveAttribute(
      'href',
      '/sessions/s1/live'
    );
  });

  // A 390 px la riga di stato andava a capo su tre righe e spezzava «3 / giocatori» (ruling 43). jsdom non misura il
  // layout: si fissano le classi che lo decidono. Sotto `sm` la riga è una sola, che finisce coi puntini, e i giocatori
  // (con il loro « · ») non si vedono ma restano per gli screen reader (`sr-only`, non `display: none`); da `sm` in su
  // stanno come prima.
  it('la riga di stato è una sola e tronca; i giocatori, con il separatore, si vedono solo da sm in su', async () => {
    getInProgress.mockResolvedValue(session());
    vi.useFakeTimers({ shouldAdvanceTime: true });
    vi.setSystemTime(NOW);

    renderBar();

    const line = (await screen.findByText(/^In corso da 45 min/)) as HTMLElement;
    expect(line).toHaveClass('block', 'truncate');
    expect(line).not.toHaveClass('whitespace-normal');
    const players = line.querySelector('[data-slot="live-session-bar-players"]');
    // `max-sm:sr-only`: sul telefono fuori vista ma nel testo accessibile; mai `hidden` (display: none), che lo
    // toglierebbe anche a chi usa uno screen reader.
    expect(players).toHaveClass('max-sm:sr-only');
    expect(players).not.toHaveClass('hidden');
    // Il separatore sta dentro il segmento: sul telefono non resta un « · » appeso alla vista.
    expect(players?.textContent).toBe(' · 3 giocatori');
    const withoutPlayers = line.cloneNode(true) as HTMLElement;
    withoutPlayers.querySelector('[data-slot="live-session-bar-players"]')?.remove();
    expect(withoutPlayers.textContent).toBe('In corso da 45 min');
    // Il testo dei due segmenti, insieme, è quello di sempre, e quello che si sente.
    expect(line).toHaveTextContent('In corso da 45 min · 3 giocatori');
    expect(screen.getByRole('complementary', { name: 'Partita in corso' })).toHaveTextContent(
      '· 3 giocatori'
    );
  });

  it('in pausa la riga è la stessa: una riga, e i giocatori fuori vista ma non nascosti sul telefono', async () => {
    getInProgress.mockResolvedValue(
      session({ status: 'Paused', startedAt: minutesAgo(300), pausedAt: minutesAgo(70) })
    );
    vi.useFakeTimers({ shouldAdvanceTime: true });
    vi.setSystemTime(NOW);

    renderBar();

    const line = (await screen.findByText(/^In pausa da 1 h 10 min/)) as HTMLElement;
    expect(line).toHaveClass('block', 'truncate');
    const players = line.querySelector('[data-slot="live-session-bar-players"]');
    expect(players).toHaveClass('max-sm:sr-only');
    expect(players).not.toHaveClass('hidden');
  });

  it("in pausa dice «In pausa da» contando dall'ora della pausa", async () => {
    getInProgress.mockResolvedValue(
      session({ status: 'Paused', startedAt: minutesAgo(300), pausedAt: minutesAgo(120) })
    );
    vi.useFakeTimers({ shouldAdvanceTime: true });
    vi.setSystemTime(NOW);

    renderBar();

    expect(await screen.findByText(/In pausa da 2 ore/)).toBeInTheDocument();
  });

  it('un giocatore solo, al singolare', async () => {
    getInProgress.mockResolvedValue(session({ playerCount: 1 }));
    vi.useFakeTimers({ shouldAdvanceTime: true });
    vi.setSystemTime(NOW);

    renderBar();

    expect(await screen.findByText(/· 1 giocatore$/)).toBeInTheDocument();
  });

  it('la tinta del gioco sta su un ambito, e il titolo lungo non esce dalla barra', async () => {
    getInProgress.mockResolvedValue(
      session({
        game: {
          id: 'g1',
          isPrivate: false,
          title: 'Un titolo molto lungo che non ci sta tutto',
          tint: 'Notte',
          coverUrl: null,
        },
      })
    );

    renderBar();

    const region = await screen.findByRole('complementary', { name: 'Partita in corso' });
    expect(region.closest('[data-tint]')).toHaveAttribute('data-tint', 'Notte');
    expect(screen.getByText('Un titolo molto lungo che non ci sta tutto')).toHaveClass('truncate');
  });

  it('la miniatura è la copertina; senza copertina, un quadrato della tinta', async () => {
    getInProgress.mockResolvedValue(session());
    const { unmount } = renderBar();
    await screen.findByRole('complementary', { name: 'Partita in corso' });
    // Decorative (alt=""): it has no role, so it is read from the DOM.
    expect(document.querySelector('img')).toHaveAttribute(
      'src',
      'https://cdn.example.com/wingspan.jpg'
    );
    unmount();

    getInProgress.mockResolvedValue(
      session({
        game: { id: 'g1', isPrivate: false, title: 'Wingspan', tint: 'Bosco', coverUrl: null },
      })
    );
    renderBar();
    await screen.findByRole('complementary', { name: 'Partita in corso' });
    expect(document.querySelector('img')).toBeNull();
    expect(document.querySelector('[data-slot="live-session-bar-thumb"]')).toHaveClass('bg-tint');
  });

  it('una copertina su un host BGG non arriva al browser: resta il quadrato della tinta', async () => {
    getInProgress.mockResolvedValue(
      session({
        game: {
          id: 'g1',
          isPrivate: false,
          title: 'Wingspan',
          tint: 'Bosco',
          coverUrl: 'https://cf.geekdo-images.com/abc/pic1.jpg',
        },
      })
    );

    renderBar();

    await screen.findByRole('complementary', { name: 'Partita in corso' });
    expect(document.querySelector('img')).toBeNull();
    expect(document.querySelector('[data-slot="live-session-bar-thumb"]')).toHaveClass('bg-tint');
    // Blocked is half of the guard's contract: the attempt is also counted, for the SLO=0 metric.
    expect(reportBggAttempt).toHaveBeenCalledWith('https://cf.geekdo-images.com/abc/pic1.jpg');
  });
});

describe("LiveSessionBar — quando non c'è", () => {
  it('con la risposta null non rende niente', async () => {
    getInProgress.mockResolvedValue(null);

    renderBar();
    await settled();

    expect(bar()).toBeNull();
  });

  it('mentre carica non rende niente', () => {
    getInProgress.mockReturnValue(new Promise(() => undefined));

    renderBar();

    expect(bar()).toBeNull();
  });

  it("se la PRIMA lettura fallisce non rende niente: non c'è un dato da tenere", async () => {
    getInProgress.mockRejectedValue(new Error('boom'));

    const { queryClient } = renderBar();
    // retry: 1 — the second answer is the failure the bar acts on.
    await waitFor(() => expect(getInProgress).toHaveBeenCalledTimes(2));
    await act(async () => {
      await Promise.resolve();
    });

    expect(queryClient.getQueryState(inProgressLiveSessionKey)).toMatchObject({ status: 'error' });
    expect(queryClient.getQueryData(inProgressLiveSessionKey)).toBeUndefined();
    expect(bar()).toBeNull();
  });

  it.each(['/sessions/s1/live', '/sessions/s1/live/', '/library/g1/play', '/game-nights/n1/live'])(
    'su %s (rotta immersiva) non rende niente',
    async path => {
      mockPathname = path;
      getInProgress.mockResolvedValue(session());

      renderBar();
      await settled();

      expect(bar()).toBeNull();
    }
  );
});

describe('LiveSessionBar — la pagina del gioco di quella partita', () => {
  it.each(['/library/g1', '/library/g1/'])(
    'su %s, il gioco della partita, non rende niente',
    async path => {
      mockPathname = path;
      getInProgress.mockResolvedValue(session());

      renderBar();
      await settled();

      expect(bar()).toBeNull();
    }
  );

  it('su /library/private/p1, il gioco privato della partita, non rende niente', async () => {
    mockPathname = '/library/private/p1';
    getInProgress.mockResolvedValue(
      session({
        game: { id: 'p1', isPrivate: true, title: 'Il mio', tint: 'Terracotta', coverUrl: null },
      })
    );

    renderBar();
    await settled();

    expect(bar()).toBeNull();
  });

  it.each([
    ['/library/g2', 'la pagina di un altro gioco'],
    ['/library', 'la libreria'],
    ['/library/g1/agent', 'la chat del gioco, sottopagina'],
    ['/library/private/g1', 'un gioco privato con lo stesso id di un gioco del catalogo'],
    ['/games', "un'altra sezione"],
  ])('su %s (%s) si vede', async path => {
    mockPathname = path;
    getInProgress.mockResolvedValue(session());

    renderBar();

    expect(
      await screen.findByRole('complementary', { name: 'Partita in corso' })
    ).toBeInTheDocument();
  });

  it('una partita su un gioco privato non si nasconde sulla pagina di un gioco del catalogo con lo stesso id', async () => {
    mockPathname = '/library/p1';
    getInProgress.mockResolvedValue(
      session({
        game: { id: 'p1', isPrivate: true, title: 'Il mio', tint: 'Terracotta', coverUrl: null },
      })
    );

    renderBar();

    expect(
      await screen.findByRole('complementary', { name: 'Partita in corso' })
    ).toBeInTheDocument();
  });

  it('una partita senza un gioco leggibile (nome libero) si vede anche sulla pagina di un gioco', async () => {
    mockPathname = '/library/g1';
    getInProgress.mockResolvedValue(
      session({
        game: { id: null, isPrivate: false, title: 'Briscola', tint: 'Terracotta', coverUrl: null },
      })
    );

    renderBar();

    expect(await screen.findByText('Briscola')).toBeInTheDocument();
  });
});

describe('LiveSessionBar — il testo si ridisegna', () => {
  it("ogni 30 secondi, e l'intervallo si cancella allo smontaggio", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    vi.setSystemTime(NOW);
    getInProgress.mockResolvedValue(session({ startedAt: minutesAgo(45) }));
    const setIntervalSpy = vi.spyOn(globalThis, 'setInterval');
    const clearIntervalSpy = vi.spyOn(globalThis, 'clearInterval');

    const { unmount } = renderBar();
    expect(await screen.findByText(/In corso da 45 min/)).toBeInTheDocument();

    await act(async () => {
      await vi.advanceTimersByTimeAsync(60_000);
    });

    expect(screen.getByText(/In corso da 46 min/)).toBeInTheDocument();

    const barInterval = setIntervalSpy.mock.calls.findIndex(([, delay]) => delay === 30_000);
    expect(barInterval).toBeGreaterThanOrEqual(0);
    const barIntervalId = setIntervalSpy.mock.results[barInterval]?.value;

    unmount();

    expect(clearIntervalSpy).toHaveBeenCalledWith(barIntervalId);
  });
});

describe('LiveSessionBar — dopo un errore di rilettura', () => {
  it("una rilettura che fallisce dopo una lettura riuscita tiene l'ultimo dato buono", async () => {
    // Un errore di rete non spegne una partita che c'era: la barra aspetta la rilettura successiva.
    getInProgress.mockResolvedValueOnce(session());
    const { queryClient } = renderBar();
    expect(
      await screen.findByRole('complementary', { name: 'Partita in corso' })
    ).toHaveTextContent('Wingspan');

    getInProgress.mockRejectedValue(new Error('rete'));
    await refetchAndRedraw(queryClient);

    // La rilettura è fallita (e ritentata una volta, retry: 1), e il dato di prima è ancora lì.
    expect(getInProgress).toHaveBeenCalledTimes(3);
    expect(queryClient.getQueryState(inProgressLiveSessionKey)).toMatchObject({ status: 'error' });
    expect(bar()).toHaveTextContent('Wingspan');
    expect(screen.getByRole('link', { name: /Riprendi/ })).toHaveAttribute(
      'href',
      '/sessions/s1/live'
    );
  });

  it('e la rilettura successiva, riuscita, lo corregge: senza partita la barra se ne va', async () => {
    getInProgress.mockResolvedValueOnce(session());
    const { queryClient } = renderBar();
    await screen.findByRole('complementary', { name: 'Partita in corso' });
    getInProgress.mockRejectedValueOnce(new Error('rete')).mockRejectedValueOnce(new Error('rete'));
    await refetchAndRedraw(queryClient);
    expect(queryClient.getQueryState(inProgressLiveSessionKey)).toMatchObject({ status: 'error' });
    expect(bar()).not.toBeNull();

    getInProgress.mockResolvedValue(null);
    await refetchAndRedraw(queryClient);

    expect(queryClient.getQueryState(inProgressLiveSessionKey)).toMatchObject({
      status: 'success',
    });
    expect(bar()).toBeNull();
  });
});

describe('LiveSessionBar — resta in vista mentre la pagina scorre (#5487)', () => {
  // Decisione del 2026-12-25: fissa, come nella spec («come la canzone su Spotify»). jsdom non fa layout: qui si fissa il
  // contratto delle classi; la misura vera, nel browser, scorre la pagina e legge dove sta la barra.
  const source = (path: string): string =>
    readFileSync(join(process.cwd(), 'src', 'components', 'layout', 'AppNav', path), 'utf8');

  it('si attacca subito sotto le barre in alto, che sono alte 14 e stanno sopra di lei', async () => {
    getInProgress.mockResolvedValue(session());
    renderBar();

    const region = await screen.findByRole('complementary', { name: 'Partita in corso' });
    const scope = region.closest('[data-tint]');
    expect(scope).toHaveClass('sticky', 'top-14', 'z-30');
    for (const bar of ['AppTopBar.tsx', 'MobileTopBar.tsx']) {
      expect(source(bar), bar).toMatch(/'sticky top-0 z-40 [^']*\bh-14\b/);
    }
  });

  it('ha un fondo pieno, quello della pagina: quello che scorre sotto non si vede attraverso', async () => {
    getInProgress.mockResolvedValue(session());
    renderBar();

    const region = await screen.findByRole('complementary', { name: 'Partita in corso' });
    expect(region.closest('[data-tint]')).toHaveClass('bg-[var(--bg)]');
  });
});

describe('LiveSessionBar — «Riprendi» è un bersaglio da 44 px', () => {
  // jsdom non fa layout: qui si fissa il contratto delle classi, come per le azioni delle sezioni della pagina del
  // gioco (#5409); la misura vera, nel browser, è in `e2e/flows/game-chat-fits-viewport.spec.ts`.
  it('il link è alto e largo almeno 44, e la pillola da 36 del mockup sta dentro', async () => {
    getInProgress.mockResolvedValue(session());
    renderBar();

    const link = await screen.findByRole('link', { name: /Riprendi/ });

    expect(link).toHaveClass('inline-flex', 'items-center', 'justify-center');
    expect(link).toHaveClass('min-h-11', 'min-w-11');
    // I 4 + 4 px in più della pillola da 36 li riprendono i margini negativi: la barra non cresce.
    expect(link).toHaveClass('-my-1');
    const pill = link.querySelector('[data-slot="live-session-bar-resume-pill"]');
    expect(pill).toHaveClass('min-h-9', 'rounded-full', 'bg-tint-cta', 'text-tint-cta-fg');
  });

  it('il fuoco da tastiera cerchia la pillola, non il rettangolo da 44', async () => {
    getInProgress.mockResolvedValue(session());
    renderBar();

    const link = await screen.findByRole('link', { name: /Riprendi/ });

    expect(link).toHaveClass('group', 'focus-visible:outline-none');
    expect(link.querySelector('[data-slot="live-session-bar-resume-pill"]')).toHaveClass(
      'group-focus-visible:ring-2',
      'group-focus-visible:ring-ring'
    );
  });
});
