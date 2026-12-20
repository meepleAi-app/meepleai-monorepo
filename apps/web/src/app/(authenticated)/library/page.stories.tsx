/**
 * @mockup admin-mockups/design_files/page-library-home-and-nav.html
 *
 * La libreria come home — #5464, tappa 4 di #5297. Il punto d'ingresso della pagina (`/library`), a due larghezze: la
 * griglia a due colonne del telefono (mockup, state-01-default) e quella larga del desktop. Gli altri stati (vuota,
 * caricamento, errore, filtri, ricerca senza risultati) sono in `_content.stories.tsx`.
 *
 * Il server risponde `GET /api/v1/library/home`; qui con i giochi (Default, MobileVariant) o con l'elenco vuoto (Empty).
 */

import { http, HttpResponse } from 'msw';

import LibraryPage from './page';

import type { Meta, StoryObj } from '@storybook/react';

const HOME_URL = '*/api/v1/library/home';

const HOME_WITH_GAMES = {
  games: [
    {
      gameId: '00000000-0000-4000-8000-000000000001',
      isPrivate: false,
      title: 'Wingspan',
      tint: 'Bosco',
      coverUrl: null,
      minPlayers: 1,
      maxPlayers: 5,
      rulesReady: true,
      lastCompletedAt: '2026-12-02T20:15:00Z',
      inProgress: false,
    },
    {
      gameId: '00000000-0000-4000-8000-000000000002',
      isPrivate: false,
      title: 'Brass: Birmingham',
      tint: 'Notte',
      coverUrl: null,
      minPlayers: 2,
      maxPlayers: 4,
      rulesReady: true,
      lastCompletedAt: null,
      inProgress: true,
    },
    {
      gameId: '00000000-0000-4000-8000-000000000003',
      isPrivate: false,
      title: 'Azul',
      tint: 'Petrolio',
      coverUrl: null,
      minPlayers: 2,
      maxPlayers: 4,
      rulesReady: false,
      lastCompletedAt: null,
      inProgress: false,
    },
    {
      gameId: '00000000-0000-4000-8000-000000000004',
      isPrivate: true,
      title: 'Draghi di casa',
      tint: 'Terracotta',
      coverUrl: null,
      minPlayers: 2,
      maxPlayers: 6,
      rulesReady: false,
      lastCompletedAt: null,
      inProgress: false,
    },
  ],
};

const withGames = [http.get(HOME_URL, () => HttpResponse.json(HOME_WITH_GAMES))];
const withoutGames = [http.get(HOME_URL, () => HttpResponse.json({ games: [] }))];

const meta: Meta<typeof LibraryPage> = {
  title: 'Pages/SP4/Library / Page Variants',
  component: LibraryPage,
  parameters: {
    layout: 'fullscreen',
    nextjs: { appDirectory: true },
    docs: {
      description: {
        component:
          '#5464, tappa 4 di #5297. `/library` è la home: «I miei giochi», ricerca, tre filtri e la griglia dei giochi del catalogo e privati. Default = desktop, MobileVariant = telefono (<768px), Empty = la libreria vuota.',
      },
    },
    // `Default`/`MobileVariant` coprono `default` e `Empty` copre `empty`; gli altri stati sono in `_content.stories.tsx`.
    // L'euristica del gate non legge gli stati dai gestori, quindi si dichiarano (#2342 Task 4).
    canonicalStates: ['default', 'empty'],
  },
};

export default meta;

type Story = StoryObj<typeof LibraryPage>;

/** Desktop: la griglia larga, la ricerca e i filtri sulla stessa riga. */
export const Default: Story = {
  name: 'Desktop',
  parameters: {
    viewport: { defaultViewport: 'desktop' },
    msw: { handlers: withGames },
  },
};

/** Telefono (<768px): la griglia a due colonne del mockup. */
export const MobileVariant: Story = {
  name: 'Telefono',
  parameters: {
    viewport: { defaultViewport: 'mobile1' },
    msw: { handlers: withGames },
  },
};

/** La libreria vuota: l'invito ad aggiungere il primo gioco. */
export const Empty: Story = {
  name: 'Libreria vuota',
  parameters: {
    viewport: { defaultViewport: 'desktop' },
    msw: { handlers: withoutGames },
  },
};
