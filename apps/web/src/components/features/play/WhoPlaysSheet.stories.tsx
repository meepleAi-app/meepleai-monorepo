/**
 * @mockup admin-mockups/design_files/page-game-and-who-plays.html
 *
 * #5315 (tappa 2 di #5297): il foglio «Chi gioca?» negli stati del mockup approvato:
 * - `Sheet` — state-05-sheet: l'host, i compagni recenti, l'ospite, il punteggio chiuso;
 * - `SheetScoringOpen` — state-06-sheet-scoring-open: il punteggio del toolkit aperto come elenco;
 * - `SheetQuotaError` — state-07-sheet-quota-error: l'avvio rifiutato per la quota del piano gratuito.
 * Fuori dal mockup, `SheetNamesakes`: due compagni con lo stesso nome, distinti dal giorno dell'ultima partita insieme.
 *
 * Su telefono il foglio sale dal basso, da `lg` è una finestra centrata: è lo stesso DOM, si vede cambiando la
 * viewport. I dati arrivano da MSW; i nomi sono inventati.
 */

import { useState, type JSX, type ReactNode } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { expect, userEvent, waitFor, within } from 'storybook/test';

import { WhoPlaysSheet } from './WhoPlaysSheet';

import type { Meta, StoryObj } from '@storybook/react';

const GAME_ID = '11111111-1111-4111-8111-111111111111';
/**
 * Storybook shares one QueryClient among the stories, with an infinite staleTime: a story that reads a different toolkit
 * uses its own game id, or it would see the answer cached by the story before it.
 */
const TOOLKIT_GAME_ID = '66666666-6666-4666-8666-666666666666';
const PRIVATE_GAME_ID = '77777777-7777-4777-8777-777777777777';

const COMPANIONS = [
  {
    userId: '22222222-2222-4222-8222-222222222222',
    displayName: 'Marco',
    lastPlayedAt: '2026-12-10T18:00:00Z',
  },
  {
    userId: '33333333-3333-4333-8333-333333333333',
    displayName: 'Giulia',
    lastPlayedAt: '2026-12-08T20:00:00Z',
  },
  {
    userId: '44444444-4444-4444-8444-444444444444',
    displayName: 'Luca',
    lastPlayedAt: '2026-12-05T21:00:00Z',
  },
  { userId: null, displayName: 'Sara', lastPlayedAt: '2026-12-01T19:30:00Z' },
];

const WINGSPAN_TOOLKIT = {
  isPublished: true,
  scoringTemplate: {
    dimensions: ['Uccelli', 'Bonus', 'Uova'],
    defaultUnit: 'pt',
    scoreType: 'Points',
  },
};

/** The user who sits as the host, in the shape of `CurrentUserResponseSchema` (`id` is a uuid). */
const ME = {
  id: '88888888-8888-4888-8888-888888888888',
  email: 'aaron@example.com',
  displayName: 'Aaron',
  role: 'user',
};

type Scenario = 'default' | 'scoring-open' | 'quota-error';

/**
 * A story's `msw.handlers` array REPLACES the global one of `.storybook/preview.tsx` (Storybook merges objects, not
 * arrays): `auth/me` is answered here too, or there is no user, no host, and every control of the table stays off.
 */
function handlersFor(scenario: Scenario) {
  return [
    http.get('*/api/v1/auth/me', () => HttpResponse.json({ user: ME })),
    http.get('*/api/v1/live-sessions/recent-companions', () => HttpResponse.json(COMPANIONS)),
    http.get('*/api/v1/game-toolkits/by-game/:gameId', () =>
      HttpResponse.json(scenario === 'scoring-open' ? [WINGSPAN_TOOLKIT] : [])
    ),
    http.post('*/api/v1/live-sessions', () =>
      scenario === 'quota-error'
        ? HttpResponse.json(
            {
              error: 'quota_exceeded',
              message: 'Session limit reached (3 active sessions for free tier).',
            },
            { status: 400 }
          )
        : HttpResponse.json('55555555-5555-4555-8555-555555555555', { status: 201 })
    ),
    http.get('*/api/v1/users/:userId/session-quota', () =>
      HttpResponse.json({
        currentSessions: 3,
        maxSessions: 3,
        remainingSlots: 0,
        canCreateNew: false,
        isUnlimited: false,
        userTier: 'free',
      })
    ),
  ];
}

const meta = {
  title: 'Features/Play/WhoPlaysSheet',
  component: WhoPlaysSheet,
  args: {
    open: true,
    onOpenChange: () => undefined,
    game: { kind: 'catalog', id: GAME_ID, title: 'Wingspan', tint: 'Bosco', coverUrl: null },
  },
  parameters: {
    layout: 'fullscreen',
    nextjs: { appDirectory: true, navigation: { pathname: `/library/${GAME_ID}`, query: {} } },
    chromatic: { viewports: [390, 1280] },
    msw: { handlers: handlersFor('default') },
  },
} satisfies Meta<typeof WhoPlaysSheet>;

export default meta;
type Story = StoryObj<typeof meta>;

/**
 * Marco seduto con un tocco. Il chip si abilita quando l'utente (l'host) è arrivato: un clic prima non farebbe niente.
 */
async function seatMarco(sheet: ReturnType<typeof within>): Promise<void> {
  const marco = await sheet.findByRole('button', { name: /Marco/ });
  await waitFor(() => expect(marco).toBeEnabled());
  await userEvent.click(marco);
  await expect(sheet.getByRole('button', { name: /Marco/, pressed: true })).toBeInTheDocument();
}

/** state-05-sheet: Marco seduto con un tocco, Paolo aggiunto come ospite, il punteggio chiuso su «Punti». */
export const Sheet: Story = {
  play: async () => {
    const sheet = within(document.body);
    await seatMarco(sheet);
    await userEvent.type(sheet.getByRole('textbox', { name: /Nome dell'ospite/ }), 'Paolo');
    await userEvent.click(sheet.getByRole('button', { name: 'Aggiungi' }));
    await expect(sheet.getByRole('button', { name: 'Togli Paolo dal tavolo' })).toBeInTheDocument();
    await expect(sheet.getByRole('button', { name: /Punteggio.*Punti/ })).toBeInTheDocument();
  },
};

/** state-06-sheet-scoring-open: il punteggio dal toolkit del gioco, aperto come elenco da modificare. */
export const SheetScoringOpen: Story = {
  args: { game: { kind: 'catalog', id: TOOLKIT_GAME_ID, title: 'Wingspan', tint: 'Bosco' } },
  parameters: { msw: { handlers: handlersFor('scoring-open') } },
  play: async () => {
    const sheet = within(document.body);
    await seatMarco(sheet);
    await userEvent.click(await sheet.findByRole('button', { name: /Punteggio.*Uccelli/ }));
    await expect(sheet.getByText(/dal toolkit/)).toBeInTheDocument();
  },
};

/** state-07-sheet-quota-error: l'avvio rifiutato per la quota; nessuna partita creata a metà. */
export const SheetQuotaError: Story = {
  parameters: { msw: { handlers: handlersFor('quota-error') } },
  play: async () => {
    const sheet = within(document.body);
    await seatMarco(sheet);
    const start = sheet.getByRole('button', { name: /Inizia la partita/ });
    await waitFor(() => expect(start).toBeEnabled());
    await userEvent.click(start);
    await expect(await sheet.findByRole('alert')).toHaveTextContent('Hai già 3 partite in corso');
  },
};

/**
 * Two companions with the same profile name: each chip, and each seat, says the day of the last game together. The
 * companions are read once per QueryClient, and Storybook shares one among the stories: this one has its own.
 */
function OwnQueryClient({ children }: { readonly children: ReactNode }): JSX.Element {
  const [client] = useState(
    () => new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } })
  );
  return <QueryClientProvider client={client}>{children}</QueryClientProvider>;
}

const NAMESAKES = [
  ...COMPANIONS,
  {
    userId: '99999999-9999-4999-8999-999999999999',
    displayName: 'Marco',
    lastPlayedAt: '2026-11-21T19:00:00Z',
  },
];

/** Due compagni di nome Marco: i chip e i posti dicono il giorno dell'ultima partita insieme. */
export const SheetNamesakes: Story = {
  decorators: [
    Story => (
      <OwnQueryClient>
        <Story />
      </OwnQueryClient>
    ),
  ],
  parameters: {
    msw: {
      handlers: [
        http.get('*/api/v1/live-sessions/recent-companions', () => HttpResponse.json(NAMESAKES)),
        ...handlersFor('default'),
      ],
    },
  },
  play: async () => {
    const sheet = within(document.body);
    const marcos = await sheet.findAllByRole('button', { name: /^Marco · / });
    await expect(marcos).toHaveLength(2);
    for (const marco of marcos) {
      await waitFor(() => expect(marco).toBeEnabled());
      await userEvent.click(marco);
    }
    await expect(
      sheet.getAllByRole('button', { name: /^Togli Marco · .+ dal tavolo$/ })
    ).toHaveLength(2);
  },
};

/** Un gioco privato: senza copertina, nella tinta della casa, senza «Programma per un altro giorno». */
export const PrivateGame: Story = {
  args: { game: { kind: 'private', id: PRIVATE_GAME_ID, title: 'Il gioco di casa' } },
  parameters: {
    msw: {
      handlers: [
        ...handlersFor('default'),
        http.get('*/api/v1/game-toolkits/by-private-game/:privateGameId', () =>
          HttpResponse.json([])
        ),
      ],
    },
  },
};
