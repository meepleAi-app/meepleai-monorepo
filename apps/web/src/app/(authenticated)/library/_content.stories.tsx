/**
 * @mockup admin-mockups/design_files/page-library-home-and-nav.html
 *
 * La libreria come home — #5464, tappa 4 di #5297. Gli stati del mockup, uno per storia:
 *   state-01-default  → 09 (la griglia, con un gioco privato e una partita in corso)
 *   state-02-filters  → 10 («Regole pronte»), 11 («Giocati di recente»), 14 (la ricerca senza risultati)
 *   state-06-empty    → 13 (la libreria vuota)
 *   state-07-loading  → 16
 *   state-08-error    → 17
 *
 * Il server risponde `GET /api/v1/library/home` con l'elenco intero; ricerca e filtri sono del client, quindi le storie
 * 10, 11 e 14 partono dallo stesso elenco della 09 e li fa la `play`. Nessuna copertina: le immagini di BGG non arrivano
 * mai nel browser (#2123), e la copertina mancante è lo stato che la griglia sa disegnare da sola.
 */

import { http, HttpResponse } from 'msw';
import { expect, userEvent, within } from 'storybook/test';

import { LibraryContent } from './_content';

import type { Meta, StoryObj } from '@storybook/react';

type LibraryState = 'default' | 'empty-first-run' | 'loading' | 'error';

const HOME_URL = '*/api/v1/library/home';

function game(overrides: Record<string, unknown>) {
  return {
    gameId: '00000000-0000-4000-8000-000000000000',
    isPrivate: false,
    title: 'Gioco',
    tint: 'Terracotta',
    coverUrl: null,
    minPlayers: 2,
    maxPlayers: 4,
    rulesReady: false,
    lastCompletedAt: null,
    inProgress: false,
    ...overrides,
  };
}

/** I giochi del mockup (state-01-default): uno privato, uno con la partita in corso, quattro con le regole pronte. */
const LIBRARY_HOME_GAMES = {
  games: [
    game({
      gameId: '00000000-0000-4000-8000-000000000001',
      title: 'Wingspan',
      tint: 'Bosco',
      minPlayers: 1,
      maxPlayers: 5,
      rulesReady: true,
      lastCompletedAt: '2026-12-02T20:15:00Z',
    }),
    game({
      gameId: '00000000-0000-4000-8000-000000000002',
      title: 'Brass: Birmingham',
      tint: 'Notte',
      rulesReady: true,
      inProgress: true,
    }),
    game({
      gameId: '00000000-0000-4000-8000-000000000003',
      title: 'Azul',
      tint: 'Petrolio',
      lastCompletedAt: '2025-10-15T19:00:00Z',
    }),
    game({
      gameId: '00000000-0000-4000-8000-000000000004',
      isPrivate: true,
      title: 'Draghi di casa',
      minPlayers: 2,
      maxPlayers: 6,
    }),
    game({
      gameId: '00000000-0000-4000-8000-000000000005',
      title: 'Spirit Island',
      tint: 'Viola',
      minPlayers: 1,
      rulesReady: true,
    }),
    game({
      gameId: '00000000-0000-4000-8000-000000000006',
      title: 'Cascadia',
      tint: 'Sabbia',
      minPlayers: 1,
    }),
    game({
      gameId: '00000000-0000-4000-8000-000000000007',
      title: 'Carcassonne',
      tint: 'Bordeaux',
      maxPlayers: 5,
      rulesReady: true,
    }),
    game({
      gameId: '00000000-0000-4000-8000-000000000008',
      title: 'Ark Nova',
      tint: 'Grafite',
      minPlayers: 1,
    }),
  ],
};

/**
 * «Adesso» della storia 11. `LibraryHome` legge l'orologio una volta, al montaggio, per decidere se scrivere l'anno
 * della data dell'ultima partita (`formatPlayedOn`: «mercoledì 2 dicembre» nello stesso anno, «mercoledì 15 ottobre
 * 2025» in un altro). Con l'orologio vero, dal 1° gennaio 2027 la data di Wingspan (2 dicembre 2026) prenderebbe l'anno
 * e il riferimento pixel `library-11-recent` diventerebbe rosso senza che nessuno abbia toccato la grafica.
 */
const FRAME_NOW = Date.parse('2026-12-20T12:00:00Z');

/**
 * Ferma `new Date()` e `Date.now()` per la durata della storia (`beforeEach` di Storybook gira prima del render, e il
 * suo ritorno quando la storia si smonta): il resto, `new Date(valore)` compreso, è il `Date` vero.
 */
function pinClock(): () => void {
  const RealDate = globalThis.Date;
  globalThis.Date = new Proxy(RealDate, {
    construct: (target, args, newTarget) =>
      Reflect.construct(target, args.length === 0 ? [FRAME_NOW] : args, newTarget),
    get: (target, property, receiver) =>
      property === 'now' ? () => FRAME_NOW : Reflect.get(target, property, receiver),
  });
  return () => {
    globalThis.Date = RealDate;
  };
}

function mswForState(state: LibraryState) {
  if (state === 'loading') {
    return [http.get(HOME_URL, () => new Promise<Response>(() => {}))];
  }
  if (state === 'error') {
    return [
      http.get(HOME_URL, () => HttpResponse.json({ error: 'server error' }, { status: 500 })),
    ];
  }
  if (state.startsWith('empty')) {
    return [http.get(HOME_URL, () => HttpResponse.json({ games: [] }))];
  }
  return [http.get(HOME_URL, () => HttpResponse.json(LIBRARY_HOME_GAMES))];
}

const meta: Meta<typeof LibraryContent> = {
  title: 'Pages/SP4/Library / Mockup Matrix',
  component: LibraryContent,
  parameters: {
    layout: 'fullscreen',
    // I quattro stati canonici del mockup, uno per storia (09–11 e 14 default, 13 empty, 16 loading, 17 error):
    // li legge `pnpm lint:storybook-states` dal `story_path` della fidelity.
    canonicalStates: ['default', 'empty', 'loading', 'error'],
    docs: {
      description: {
        component:
          '#5464, tappa 4 di #5297. La libreria come home: «I miei giochi», ricerca, tre filtri e la griglia dei giochi del catalogo e privati (mockup page-library-home-and-nav.html, stati 01, 02, 06, 07 e 08). Il filtro e la ricerca sono del client; il server manda `GET /api/v1/library/home` intero.',
      },
    },
  },
};
export default meta;

type Story = StoryObj<typeof LibraryContent>;

export const Frame09_Default: Story = {
  name: '09 · Default · I miei giochi',
  parameters: { msw: { handlers: mswForState('default') } },
};

export const Frame10_RulesReady: Story = {
  name: '10 · Filtro «Regole pronte»',
  parameters: { msw: { handlers: mswForState('default') } },
  play: async ({ canvasElement }) => {
    const canvas = within(canvasElement);
    await userEvent.click(await canvas.findByRole('button', { name: 'Regole pronte' }));
    await expect(canvas.getByRole('button', { name: 'Regole pronte' })).toHaveAttribute(
      'aria-pressed',
      'true'
    );
  },
};

export const Frame11_Recent: Story = {
  name: '11 · Filtro «Giocati di recente»',
  parameters: { msw: { handlers: mswForState('default') } },
  beforeEach: pinClock,
  play: async ({ canvasElement }) => {
    const canvas = within(canvasElement);
    await userEvent.click(await canvas.findByRole('button', { name: 'Giocati di recente' }));
    await expect(canvas.getByText('in corso')).toBeInTheDocument();
  },
};

export const Frame13_EmptyFirstRun: Story = {
  name: '13 · Libreria vuota',
  parameters: { msw: { handlers: mswForState('empty-first-run') } },
};

export const Frame14_SearchNoResults: Story = {
  name: '14 · Ricerca senza risultati',
  parameters: { msw: { handlers: mswForState('default') } },
  play: async ({ canvasElement }) => {
    const canvas = within(canvasElement);
    await userEvent.type(
      await canvas.findByRole('searchbox', { name: 'Cerca un gioco' }),
      'terraforming'
    );
    await expect(canvas.getByText('Nessun gioco trovato')).toBeInTheDocument();
  },
};

export const Frame16_Loading: Story = {
  name: '16 · Caricamento',
  parameters: { msw: { handlers: mswForState('loading') } },
};

export const Frame17_ErrorState: Story = {
  name: '17 · Errore',
  parameters: { msw: { handlers: mswForState('error') } },
};
