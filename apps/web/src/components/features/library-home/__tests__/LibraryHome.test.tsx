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
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'jest-axe';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { SHOWN_BY_MOBILE_TOP_BAR } from '@/components/layout/AppNav/MobileTopBar';
import { LibraryHomeResponseSchema } from '@/lib/api/schemas/library-home.schemas';
import { invalidateLibraryHome, libraryHomeKey } from '@/lib/library/library-home-cache';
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

function newQueryClient() {
  const queryClient = makeQueryClient();
  // L'attesa fra un tentativo e il successivo (1 s, un solo tentativo): il resto dei default è quello dell'app.
  queryClient.setDefaultOptions({
    ...queryClient.getDefaultOptions(),
    queries: { ...queryClient.getDefaultOptions().queries, retryDelay: 0 },
  });
  return queryClient;
}

/** Monta la home; passando lo stesso client si «torna sulla pagina» con la cache di prima. */
function renderHome(queryClient = newQueryClient()) {
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  return { ...render(<LibraryHome />, { wrapper }), queryClient };
}

/**
 * La scheda di un gioco, trovata per il suo nome accessibile: il titolo, il sottotitolo, e «, regole pronte» e
 * «, gioco privato» quando valgono.
 */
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

  it("sul telefono l'h1 è fuori vista: la barra in alto dice già il titolo della sezione (#5487)", async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    expect(screen.getByRole('heading', { level: 1, name: 'I miei giochi' })).toHaveClass(
      SHOWN_BY_MOBILE_TOP_BAR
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

  it('sono link con data-slot per gli e2e, e un nome accessibile che dice giocatori, «regole pronte» e «gioco privato»', async () => {
    answerWith(rawLibrary());
    renderHome();
    await waitForGrid();

    const links = [...document.querySelectorAll('a[data-slot="library-grid-card"]')];
    expect(links.map(link => link.getAttribute('aria-label'))).toEqual([
      'Azul, 2–4 giocatori',
      'Brass: Birmingham, 2–4 giocatori, regole pronte',
      'Draghi di casa, 2–6 giocatori, gioco privato',
      'Wingspan, 1–5 giocatori, regole pronte',
    ]);
  });

  // Un `aria-label` su un link sostituisce il nome che verrebbe dal contenuto: se non ripete il sottotitolo, chi usa
  // uno screen reader non sente mai «in corso» né il giorno dell'ultima partita, che sono il motivo del filtro.
  it('il nome accessibile ha lo stesso sottotitolo che la scheda disegna, con ogni filtro', async () => {
    answerWith({
      games: [
        rawGame({ lastCompletedAt: new Date(2026, 11, 2, 12).toISOString() }),
        rawGame({ gameId: 'g2', title: 'Brass: Birmingham', inProgress: true }),
        rawGame({
          gameId: PRIVATE_ID,
          isPrivate: true,
          title: 'Draghi di casa',
          rulesReady: false,
          lastCompletedAt: new Date(2025, 9, 15, 12).toISOString(),
        }),
      ],
    });
    renderHome();
    await waitForGrid();
    const labels = () =>
      [...document.querySelectorAll('a[data-slot="library-grid-card"]')].map(link =>
        link.getAttribute('aria-label')
      );

    await userEvent.click(screen.getByRole('button', { name: 'Giocati di recente' }));

    expect(labels()).toEqual([
      'Brass: Birmingham, in corso, regole pronte',
      'Wingspan, mercoledì 2 dicembre, regole pronte',
      'Draghi di casa, mercoledì 15 ottobre 2025, gioco privato',
    ]);
    // Il sottotitolo è quello che la scheda mostra, parola per parola: il nome non ne inventa uno suo.
    expect(within(card('Brass: Birmingham')).getByText('in corso')).toBeInTheDocument();
    expect(within(card('Wingspan')).getByText('mercoledì 2 dicembre')).toBeInTheDocument();
    expect(
      within(card('Draghi di casa')).getByText('mercoledì 15 ottobre 2025')
    ).toBeInTheDocument();

    // Con un altro filtro il sottotitolo torna a essere i giocatori, e il nome lo segue.
    await userEvent.click(screen.getByRole('button', { name: 'Tutti' }));
    expect(labels()).toEqual([
      'Brass: Birmingham, 1–5 giocatori, regole pronte',
      'Draghi di casa, 1–5 giocatori, gioco privato',
      'Wingspan, 1–5 giocatori, regole pronte',
    ]);
  });

  it('un gioco privato con le regole pronte le dice entrambe', async () => {
    answerWith({
      games: [rawGame({ gameId: PRIVATE_ID, isPrivate: true, title: 'Draghi', rulesReady: true })],
    });
    renderHome();

    expect(
      await screen.findByRole('link', {
        name: 'Draghi, 1–5 giocatori, regole pronte, gioco privato',
      })
    ).toBe(card('Draghi'));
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

  describe('la tinta del gioco senza copertina', () => {
    // «Un gioco senza copertina usa la sua tinta» (mockup). La `MeepleCard` senza immagine disegna una fascia con
    // l'emoji (`cover-emoji-band`, 100px sul colore dell'entità); la scheda la ritocca per `data-slot`: `bg-tint`
    // dallo scope `data-tint` della scheda, a tutta l'area della copertina. jsdom non applica il CSS: qui si fissa
    // il contratto del DOM (la fascia sta dentro lo scope giusto, la regola c'è); il colore che ne esce lo misura
    // il browser (Storybook, `getComputedStyle`), come nel report del task.
    const COVER = 'https://covers.meepleai.app/wingspan/cover.webp';

    it('ogni scheda senza copertina ha la fascia dentro lo scope della sua tinta', async () => {
      answerWith(rawLibrary());
      renderHome();
      await waitForGrid();

      const tints = new Map([
        ['Wingspan', 'Bosco'],
        ['Brass: Birmingham', 'Notte'],
        ['Azul', 'Petrolio'],
        ['Draghi di casa', 'Terracotta'],
      ]);
      for (const [title, tint] of tints) {
        const link = card(title);
        const band = link.querySelector('[data-slot="cover-emoji-band"]');
        expect(band, title).not.toBeNull();
        // `bg-tint` risolve sul `[data-tint]` più vicino: è quello della scheda, non uno più in alto.
        expect(band?.closest('[data-tint]'), title).toBe(link);
        expect(link, title).toHaveAttribute('data-tint', tint);
      }
    });

    it("la regola riempie l'area della copertina con la tinta e toglie lo sfondo dell'entità", async () => {
      answerWith(rawLibrary());
      renderHome();
      await waitForGrid();

      const classes = card('Wingspan').className;
      expect(classes).toContain('[&_[data-slot=cover-emoji-band]]:bg-tint!');
      expect(classes).toContain('[&_[data-slot=cover-emoji-band]]:bg-none!');
      expect(classes).toContain('[&_[data-slot=cover-emoji-band]]:h-full!');
    });

    it("con una copertina la fascia non c'è: la regola non ha niente da colorare e il gioco mostra la sua immagine", async () => {
      answerWith({
        games: [rawGame({ coverUrl: COVER }), rawGame({ gameId: 'g2', title: 'Azul' })],
      });
      renderHome();
      await waitForGrid();

      const withCover = card('Wingspan');
      expect(withCover.querySelector('[data-slot="cover-emoji-band"]')).toBeNull();
      expect(withCover.querySelector('img')).toHaveAttribute('src', COVER);
      expect(card('Azul').querySelector('[data-slot="cover-emoji-band"]')).not.toBeNull();
    });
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

  // WCAG 4.1.3: chi scrive nella ricerca non vede il cambio. Un messaggio di stato si annuncia solo se la regione che lo
  // porta era già nel documento quando il testo è comparso: una `role="status"` montata insieme al testo resta muta.
  describe('«Nessun gioco trovato» si annuncia (WCAG 4.1.3)', () => {
    const resultsStatus = () =>
      document.querySelector<HTMLElement>('[data-slot="library-home-results"] [role="status"]');

    it('la regione di stato è nel documento, vuota, prima che il messaggio compaia', async () => {
      answerWith(rawLibrary());
      renderHome();
      await waitForGrid();

      const region = resultsStatus();
      expect(region).not.toBeNull();
      expect(region).toBeEmptyDOMElement();

      await userEvent.type(
        screen.getByRole('searchbox', { name: 'Cerca un gioco' }),
        'terraforming'
      );

      // La stessa regione, non una nuova: è il testo che le entra dentro.
      expect(resultsStatus()).toBe(region);
      expect(region).toHaveTextContent('Nessun gioco trovato');
      // #5487: il testo della regione non cita la ricerca, che sta nel messaggio visibile fuori dalla regione.
      expect(region).not.toHaveTextContent('terraforming');
      expect(
        screen.getByText("Nella tua libreria non c'è un gioco che si chiama «terraforming».")
      ).toBeInTheDocument();
    });

    // #5487: con la ricerca nel testo, la regione cambiava a ogni tasto, e uno screen reader poteva annunciarla ogni volta.
    it('non cambia mentre si scrive: si annuncia una volta sola', async () => {
      answerWith(rawLibrary());
      renderHome();
      await waitForGrid();
      const search = screen.getByRole('searchbox', { name: 'Cerca un gioco' });

      await userEvent.type(search, 'terra');
      const region = resultsStatus();
      const announced = region?.textContent;
      expect(announced).toContain('Nessun gioco trovato');

      await userEvent.type(search, 'forming');

      expect(resultsStatus()).toBe(region);
      expect(region?.textContent).toBe(announced);
    });

    it('con una ricerca in un filtro dice che in questo elenco non c’è un gioco con quel nome', async () => {
      answerWith(rawLibrary());
      renderHome();
      await waitForGrid();

      await userEvent.click(screen.getByRole('button', { name: 'Regole pronte' }));
      await userEvent.type(screen.getByRole('searchbox', { name: 'Cerca un gioco' }), 'azul');

      expect(resultsStatus()).toHaveTextContent(
        "Nessun gioco trovato. In questo elenco non c'è un gioco con questo nome."
      );
    });

    it('si svuota quando i giochi tornano, senza smontarsi', async () => {
      answerWith(rawLibrary());
      renderHome();
      await waitForGrid();
      const search = screen.getByRole('searchbox', { name: 'Cerca un gioco' });
      await userEvent.type(search, 'terraforming');
      const region = resultsStatus();
      expect(region).toHaveTextContent('Nessun gioco trovato');

      await userEvent.clear(search);

      expect(resultsStatus()).toBe(region);
      expect(region).toBeEmptyDOMElement();
      expect(document.querySelectorAll('a[data-slot="library-grid-card"]')).not.toHaveLength(0);
    });

    it('vale anche per un filtro senza giochi', async () => {
      answerWith({ games: [rawGame({ rulesReady: false })] });
      renderHome();
      await waitForGrid();
      const region = resultsStatus();

      await userEvent.click(screen.getByRole('button', { name: 'Regole pronte' }));

      expect(resultsStatus()).toBe(region);
      expect(region).toHaveTextContent('Nessun gioco trovato');
    });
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

  it("una rilettura in secondo piano che fallisce lascia la griglia che c'era, senza pannello d'errore", async () => {
    answerWith(rawLibrary());
    const { queryClient } = renderHome();
    await waitForGrid();
    const titles = cardTitles();
    expect(titles.length).toBeGreaterThan(0);

    // La finestra torna a fuoco, o un gioco è appena stato aggiunto: la lettura riparte e il server non risponde.
    getLibraryHome.mockRejectedValue(new Error('boom'));
    await queryClient.invalidateQueries({ queryKey: libraryHomeKey });
    await waitFor(() => expect(queryClient.getQueryState(libraryHomeKey)?.status).toBe('error'));

    expect(queryClient.getQueryData(libraryHomeKey)).toBeDefined();
    expect(screen.queryByText('Non riesco a caricare la tua libreria')).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
    expect(cardTitles()).toEqual(titles);
    expect(screen.getByRole('searchbox', { name: 'Cerca un gioco' })).toBeInTheDocument();
  });

  it("senza nessun dato, invece, l'errore occupa la pagina e la griglia non c'è", async () => {
    getLibraryHome.mockRejectedValue(new Error('boom'));
    renderHome();

    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(screen.queryByRole('searchbox')).toBeNull();
    expect(screen.queryByRole('heading', { level: 2 })).toBeNull();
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

describe('LibraryHome — il ritorno sulla pagina', () => {
  // `invalidateQueries` rilegge solo le query con un osservatore montato, e il default dell'app è
  // `refetchOnMount: false` (la home lo porta a `true`): senza, chi torna su `/library` dopo una scrittura fatta
  // altrove vedeva l'elenco in cache.
  // Il client è `makeQueryClient()`, cioè i default dell'app; fra le due visite la pagina è smontata.
  const withoutPrivateGame = () => ({
    games: rawLibrary().games.filter(game => game.gameId !== PRIVATE_ID),
  });

  it('dopo una scrittura fatta altrove rilegge e mostra il nuovo elenco, senza il link morto', async () => {
    const queryClient = newQueryClient();
    answerWith(rawLibrary());
    const first = renderHome(queryClient);
    await waitForGrid();
    expect(card('Draghi di casa')).toBeInTheDocument();
    expect(getLibraryHome).toHaveBeenCalledTimes(1);
    first.unmount();

    // L'utente cancella il gioco privato da un'altra pagina: la scrittura riesce e invalida la home. Nessun
    // osservatore montato, quindi non parte nessuna lettura: la voce resta in cache, vecchia e segnata.
    answerWith(withoutPrivateGame());
    await invalidateLibraryHome(queryClient);
    expect(getLibraryHome).toHaveBeenCalledTimes(1);
    expect(queryClient.getQueryState(libraryHomeKey)?.isInvalidated).toBe(true);

    renderHome(queryClient);
    await waitFor(() => expect(getLibraryHome).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(screen.queryByRole('link', { name: /^Draghi di casa/ })).toBeNull());
    expect(cardTitles()).toHaveLength(3);
    expect(card('Azul')).toBeInTheDocument();
    expect(queryClient.getQueryState(libraryHomeKey)?.isInvalidated).toBe(false);
  });

  it('tornando senza nessuna scrittura, entro i due minuti, mostra la cache e non rilegge', async () => {
    const queryClient = newQueryClient();
    answerWith(rawLibrary());
    const first = renderHome(queryClient);
    await waitForGrid();
    first.unmount();

    // Se rilegge, il nuovo elenco sarebbe senza il gioco privato: la pagina lo mostrerebbe.
    answerWith(withoutPrivateGame());
    renderHome(queryClient);
    await waitForGrid();
    // Un giro di microtask e di timer: una lettura che partisse al montaggio sarebbe già in volo.
    await act(async () => {
      await new Promise(resolve => setTimeout(resolve, 0));
    });

    expect(getLibraryHome).toHaveBeenCalledTimes(1);
    expect(card('Draghi di casa')).toBeInTheDocument();
    expect(cardTitles()).toHaveLength(4);
  });

  it('tornando dopo i due minuti, anche senza una scrittura, rilegge', async () => {
    const queryClient = newQueryClient();
    answerWith(rawLibrary());
    const first = renderHome(queryClient);
    await waitForGrid();
    first.unmount();

    // Il tempo passa (l'orologio è finto, solo `Date`): la voce è scaduta.
    vi.setSystemTime(new Date(2026, 11, 20, 12, 2, 1));
    answerWith(withoutPrivateGame());
    renderHome(queryClient);

    await waitFor(() => expect(getLibraryHome).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(screen.queryByRole('link', { name: /^Draghi di casa/ })).toBeNull());
  });
});
