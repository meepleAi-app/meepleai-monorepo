/**
 * LibraryHome — la libreria come home (`/library`), #5464 tappa 4 di #5297.
 *
 * «I miei giochi»: la ricerca, tre filtri e la griglia dei giochi dell'utente, del catalogo e privati; ogni scheda porta
 * alla pagina del gioco. Stati 01, 02, 06, 07 e 08 del mockup `page-library-home-and-nav.html`.
 *
 * Il client vero (schema compreso) sta sotto il hook: `getLibraryHome` risponde con ciò che il server manderebbe, letto
 * dallo schema, così una tinta sconosciuta o una data senza offset arrivano alla pagina come ci arriverebbero davvero.
 * Le date in ora locale, a mezzogiorno, e l'orologio fermo al 20 dicembre 2026: il giorno non dipende dal fuso.
 */

import type { ReactNode } from 'react';

import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'jest-axe';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { LibraryHomeResponseSchema } from '@/lib/api/schemas/library-home.schemas';
import { makeQueryClient } from '@/lib/queryClient';

const getLibraryHome = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { library: { getLibraryHome } } }));

vi.mock('next/link', () => ({
  default: ({ children, href, prefetch: _prefetch, ...props }: any) => (
    <a href={href} {...props}>
      {children}
    </a>
  ),
}));

import { LibraryHome } from '../LibraryHome';

const CATALOG_ID = 'g1';
const PRIVATE_ID = 'p1';

function rawGame(overrides: Record<string, unknown> = {}) {
  return {
    gameId: CATALOG_ID,
    isPrivate: false,
    title: 'Wingspan',
    tint: 'Bosco',
    coverUrl: null,
    minPlayers: 1,
    maxPlayers: 5,
    rulesReady: true,
    lastCompletedAt: null,
    inProgress: false,
    ...overrides,
  };
}

/** I quattro giochi del mockup: due pronti, uno non pronto, uno privato. */
function rawLibrary(): { games: Record<string, unknown>[] } {
  return {
    games: [
      rawGame(),
      rawGame({
        gameId: 'g2',
        title: 'Brass: Birmingham',
        tint: 'Notte',
        minPlayers: 2,
        maxPlayers: 4,
        inProgress: true,
      }),
      rawGame({
        gameId: 'g3',
        title: 'Azul',
        tint: 'Petrolio',
        minPlayers: 2,
        maxPlayers: 4,
        rulesReady: false,
      }),
      rawGame({
        gameId: PRIVATE_ID,
        isPrivate: true,
        title: 'Draghi di casa',
        tint: 'Terracotta',
        minPlayers: 2,
        maxPlayers: 6,
        rulesReady: false,
      }),
    ],
  };
}

function answerWith(raw: unknown) {
  getLibraryHome.mockResolvedValue(LibraryHomeResponseSchema.parse(raw));
}

function renderHome() {
  const queryClient = makeQueryClient();
  // L'attesa fra un tentativo e il successivo (1 s, un solo tentativo): il resto dei default è quello dell'app.
  queryClient.setDefaultOptions({
    ...queryClient.getDefaultOptions(),
    queries: { ...queryClient.getDefaultOptions().queries, retryDelay: 0 },
  });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  return render(<LibraryHome />, { wrapper });
}

/** La scheda di un gioco, trovata per il suo nome accessibile (il titolo, più «, regole pronte» e «, gioco privato»). */
const card = (title: string) => screen.getByRole('link', { name: new RegExp(`^${title}`) });

const cardTitles = () =>
  screen
    .getAllByRole('heading', { level: 2 })
    .map(heading => heading.textContent)
    .filter(Boolean);

/** La libreria è arrivata: la ricerca e la griglia compaiono insieme, qualunque sia l'elenco. */
async function waitForGrid() {
  await screen.findByRole('searchbox', { name: 'Cerca un gioco' });
}

beforeEach(() => {
  getLibraryHome.mockReset();
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date(2026, 11, 20, 12));
});

afterEach(() => {
  vi.useRealTimers();
});

describe('LibraryHome — la struttura', () => {
  it('ha un solo h1 «I miei giochi», la ricerca e i tre filtri', async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    expect(screen.getAllByRole('heading', { level: 1 }).map(h => h.textContent)).toEqual([
      'I miei giochi',
    ]);
    const search = screen.getByRole('searchbox', { name: 'Cerca un gioco' });
    expect(search).toHaveAttribute('type', 'search');
    expect(search).toHaveAttribute('placeholder', 'Cerca un gioco');
    expect(screen.getByRole('button', { name: 'Tutti' })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('button', { name: 'Regole pronte' })).toHaveAttribute(
      'aria-pressed',
      'false'
    );
    expect(screen.getByRole('button', { name: 'Giocati di recente' })).toHaveAttribute(
      'aria-pressed',
      'false'
    );
  });

  it('«+ Aggiungi un gioco» porta al drawer di aggiunta', async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    expect(screen.getByRole('link', { name: '+ Aggiungi un gioco' })).toHaveAttribute(
      'href',
      '/library?action=add'
    );
  });

  it('non ha violazioni axe', async () => {
    answerWith(rawLibrary());
    const { container } = renderHome();
    await waitForGrid();

    expect(await axe(container)).toHaveNoViolations();
  });
});

describe('LibraryHome — le schede', () => {
  it('portano alla pagina del gioco: /library/<id> per il catalogo, /library/private/<id> per un privato', async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    expect(card('Wingspan')).toHaveAttribute('href', `/library/${CATALOG_ID}`);
    expect(card('Draghi di casa')).toHaveAttribute('href', `/library/private/${PRIVATE_ID}`);
  });

  it('sono link con data-slot per gli e2e, e un nome accessibile che dice «regole pronte» e «gioco privato»', async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    const links = [...document.querySelectorAll('a[data-slot="library-grid-card"]')];
    expect(links.map(link => link.getAttribute('aria-label'))).toEqual([
      'Azul',
      'Brass: Birmingham, regole pronte',
      'Draghi di casa, gioco privato',
      'Wingspan, regole pronte',
    ]);
  });

  it('un gioco privato con le regole pronte le dice entrambe', async () => {
    answerWith({
      games: [rawGame({ gameId: PRIVATE_ID, isPrivate: true, title: 'Draghi', rulesReady: true })],
    });
    renderHome();

    expect(await screen.findByRole('link', { name: 'Draghi, regole pronte, gioco privato' })).toBe(
      card('Draghi')
    );
  });

  it("il pallino delle regole pronte c'è solo sui giochi pronti", async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    const hasDot = (title: string) =>
      card(title).querySelector('[data-slot="rules-ready-dot"]') !== null;
    expect(hasDot('Wingspan')).toBe(true);
    expect(hasDot('Brass: Birmingham')).toBe(true);
    expect(hasDot('Azul')).toBe(false);
    expect(hasDot('Draghi di casa')).toBe(false);
  });

  it('il pallino è decorativo: il nome accessibile ha già «regole pronte»', async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    expect(card('Wingspan').querySelector('[data-slot="rules-ready-dot"]')).toHaveAttribute(
      'aria-hidden',
      'true'
    );
  });

  it('il «⋯» decorativo della MeepleCard, che starebbe sotto il pallino, è nascosto', async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    // Senza `href` la `MeepleCard` mette in alto a destra un «⋯» che compare al passaggio e non fa niente:
    // è dove sta il pallino «regole pronte». Si nasconde dalla card, per `data-slot`. Se la `MeepleCard`
    // smette di disegnarlo, il primo controllo fallisce e la regola si può togliere.
    const wingspan = card('Wingspan');
    expect(wingspan.querySelector('[data-slot="menu-placeholder"]')).not.toBeNull();
    expect(wingspan.className).toContain('[&_[data-slot=menu-placeholder]]:hidden');
  });

  it('«privato» si vede solo sul gioco privato', async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    expect(within(card('Draghi di casa')).getByText('privato')).toBeVisible();
    expect(within(card('Wingspan')).queryByText('privato')).toBeNull();
    expect(within(card('Azul')).queryByText('privato')).toBeNull();
    expect(screen.getAllByText('privato')).toHaveLength(1);
  });

  it('il sottotitolo dice i giocatori: «1–5 giocatori», «2 giocatori» se min e max sono uguali, «1 giocatore»', async () => {
    answerWith({
      games: [
        rawGame({ title: 'Wingspan' }),
        rawGame({ gameId: 'g2', title: 'Hanabi', minPlayers: 2, maxPlayers: 2 }),
        rawGame({ gameId: 'g3', title: 'Solitario', minPlayers: 1, maxPlayers: 1 }),
      ],
    });
    renderHome();
    await waitForGrid();

    expect(within(card('Wingspan')).getByText('1–5 giocatori')).toBeInTheDocument();
    expect(within(card('Hanabi')).getByText('2 giocatori')).toBeInTheDocument();
    expect(within(card('Solitario')).getByText('1 giocatore')).toBeInTheDocument();
  });

  it('senza il numero dei giocatori non ha sottotitolo', async () => {
    answerWith({ games: [rawGame({ minPlayers: null, maxPlayers: null })] });
    renderHome();
    await waitForGrid();

    expect(card('Wingspan')).not.toHaveTextContent('giocator');
  });

  it('una tinta sconosciuta nella risposta è Terracotta; le altre restano', async () => {
    answerWith({
      games: [rawGame({ tint: 'Fucsia' }), rawGame({ gameId: 'g2', title: 'Azul', tint: 'Notte' })],
    });
    renderHome();
    await waitForGrid();

    expect(card('Wingspan')).toHaveAttribute('data-tint', 'Terracotta');
    expect(card('Azul')).toHaveAttribute('data-tint', 'Notte');
  });

  it("i titoli sono h2, sotto l'h1", async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    expect(cardTitles()).toEqual(['Azul', 'Brass: Birmingham', 'Draghi di casa', 'Wingspan']);
  });
});

describe('LibraryHome — la ricerca e i filtri', () => {
  it('«Regole pronte» tiene solo i giochi pronti e si segna premuto', async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    await userEvent.click(screen.getByRole('button', { name: 'Regole pronte' }));

    expect(cardTitles()).toEqual(['Brass: Birmingham', 'Wingspan']);
    expect(screen.getByRole('button', { name: 'Regole pronte' })).toHaveAttribute(
      'aria-pressed',
      'true'
    );
    expect(screen.getByRole('button', { name: 'Tutti' })).toHaveAttribute('aria-pressed', 'false');
  });

  it('i filtri sono uno alla volta: «Tutti» li toglie', async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    await userEvent.click(screen.getByRole('button', { name: 'Regole pronte' }));
    await userEvent.click(screen.getByRole('button', { name: 'Giocati di recente' }));
    expect(screen.getByRole('button', { name: 'Regole pronte' })).toHaveAttribute(
      'aria-pressed',
      'false'
    );
    await userEvent.click(screen.getByRole('button', { name: 'Tutti' }));

    expect(cardTitles()).toHaveLength(4);
  });

  it("«Giocati di recente» mostra «in corso» e il giorno dell'ultima partita, dal più recente", async () => {
    answerWith({
      games: [
        rawGame({ lastCompletedAt: new Date(2026, 11, 2, 12).toISOString() }),
        rawGame({ gameId: 'g2', title: 'Brass: Birmingham', inProgress: true }),
        rawGame({
          gameId: PRIVATE_ID,
          isPrivate: true,
          title: 'Draghi di casa',
          lastCompletedAt: new Date(2025, 9, 15, 12).toISOString(),
        }),
        rawGame({ gameId: 'g3', title: 'Azul' }),
      ],
    });
    renderHome();
    await waitForGrid();

    await userEvent.click(screen.getByRole('button', { name: 'Giocati di recente' }));

    expect(cardTitles()).toEqual(['Brass: Birmingham', 'Wingspan', 'Draghi di casa']);
    expect(within(card('Brass: Birmingham')).getByText('in corso')).toBeInTheDocument();
    expect(within(card('Wingspan')).getByText('mercoledì 2 dicembre')).toBeInTheDocument();
    expect(
      within(card('Draghi di casa')).getByText('mercoledì 15 ottobre 2025')
    ).toBeInTheDocument();
    // La data non c'è con gli altri filtri: lì il sottotitolo dice i giocatori.
    await userEvent.click(screen.getByRole('button', { name: 'Tutti' }));
    expect(within(card('Wingspan')).getByText('1–5 giocatori')).toBeInTheDocument();
  });

  it('la ricerca non bada a maiuscole, accenti e spazi, e vale con un filtro', async () => {
    answerWith({
      games: [
        rawGame({ title: 'Catan' }),
        rawGame({ gameId: 'g2', title: 'Città', rulesReady: false }),
        rawGame({ gameId: 'g3', title: 'Azul' }),
      ],
    });
    renderHome();
    await waitForGrid();
    const search = screen.getByRole('searchbox', { name: 'Cerca un gioco' });

    await userEvent.type(search, ' CITTA ');
    expect(cardTitles()).toEqual(['Città']);

    await userEvent.click(screen.getByRole('button', { name: 'Regole pronte' }));
    // «Città» non ha le regole pronte: la ricerca resta, e col filtro non c'è più niente.
    expect(
      screen.getByRole('heading', { level: 2, name: 'Nessun gioco trovato' })
    ).toBeInTheDocument();
  });

  it('una ricerca senza risultati lo dice e offre il catalogo', async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    await userEvent.type(screen.getByRole('searchbox', { name: 'Cerca un gioco' }), 'terraforming');

    expect(
      screen.getByRole('heading', { level: 2, name: 'Nessun gioco trovato' })
    ).toBeInTheDocument();
    expect(
      screen.getByText("Nella tua libreria non c'è un gioco che si chiama «terraforming».")
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Cercalo nel catalogo' })).toHaveAttribute(
      'href',
      '/games'
    );
    // Ricerca e filtri restano: si può correggere la ricerca.
    expect(screen.getByRole('searchbox', { name: 'Cerca un gioco' })).toHaveValue('terraforming');
    expect(screen.getByRole('button', { name: 'Tutti' })).toBeInTheDocument();
  });

  it('un filtro senza giochi, senza ricerca, non parla di un gioco «che si chiama» niente', async () => {
    answerWith({ games: [rawGame({ rulesReady: false })] });
    renderHome();
    await waitForGrid();

    await userEvent.click(screen.getByRole('button', { name: 'Regole pronte' }));

    expect(
      screen.getByRole('heading', { level: 2, name: 'Nessun gioco trovato' })
    ).toBeInTheDocument();
    expect(screen.queryByText(/che si chiama/)).toBeNull();
    expect(screen.queryByRole('link', { name: 'Cercalo nel catalogo' })).toBeNull();
  });
});

describe('LibraryHome — gli altri stati', () => {
  it('mentre si carica: sei scheletri, senza testo', () => {
    getLibraryHome.mockReturnValue(new Promise(() => {}));
    const { container } = renderHome();

    expect(container.querySelectorAll('.animate-pulse')).toHaveLength(6);
    expect(screen.getByRole('heading', { level: 1, name: 'I miei giochi' })).toBeInTheDocument();
    expect(screen.queryByRole('link')).toBeNull();
    expect(container.querySelector('[aria-busy="true"]')).not.toBeNull();
  });

  it('la libreria vuota invita ad aggiungere il primo gioco, senza ricerca né filtri', async () => {
    answerWith({ games: [] });
    renderHome();

    expect(
      await screen.findByRole('heading', { level: 2, name: 'La tua libreria è vuota' })
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Aggiungi i giochi che hai: potrai fare domande sulle regole e avviare una partita con un tocco.'
      )
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: '+ Aggiungi un gioco' })).toHaveAttribute(
      'href',
      '/library?action=add'
    );
    expect(screen.getByRole('link', { name: 'Sfoglia il catalogo' })).toHaveAttribute(
      'href',
      '/games'
    );
    expect(screen.queryByRole('searchbox')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Tutti' })).toBeNull();
  });

  it("l'errore lo dice e «Riprova» rilegge la libreria", async () => {
    getLibraryHome.mockRejectedValue(new Error('boom'));
    renderHome();

    expect(await screen.findByText('Non riesco a caricare la tua libreria')).toBeInTheDocument();
    expect(screen.getByText('Controlla la connessione e riprova.')).toBeInTheDocument();
    expect(screen.getByRole('alert')).toBeInTheDocument();
    const callsBefore = getLibraryHome.mock.calls.length;

    answerWith(rawLibrary());
    await userEvent.click(screen.getByRole('button', { name: 'Riprova' }));

    await waitFor(() => expect(getLibraryHome.mock.calls.length).toBeGreaterThan(callsBefore));
    await waitForGrid();
    expect(screen.queryByText('Non riesco a caricare la tua libreria')).toBeNull();
  });
});
