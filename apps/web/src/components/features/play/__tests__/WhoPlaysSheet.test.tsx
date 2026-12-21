/**
 * @vitest-environment jsdom
 *
 * WhoPlaysSheet — il foglio «Chi gioca?» (#5315, tappa 2 di #5297). Mockup approvato:
 * admin-mockups/design_files/page-game-and-who-plays.html, stati state-05-sheet, state-06-sheet-scoring-open,
 * state-07-sheet-quota-error.
 *
 * Il foglio vero sopra il client finto (`@/lib/api`) e l'utente finto (`@/actions/auth`, la fonte di `useCurrentUser`):
 * chi siede, i nomi rifiutati, il punteggio di default, la richiesta che parte e cosa succede dopo.
 */

import { act, type ReactElement } from 'react';

import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { sessionsKeys } from '@/hooks/queries/useActiveSessions';
import { inProgressLiveSessionKey } from '@/hooks/queries/useInProgressLiveSession';
import { libraryHomeKey } from '@/lib/library/library-home-cache';
import { recentCompanionsKeys } from '@/hooks/queries/useRecentCompanions';
import { ApiError } from '@/lib/api/core/errors';
import type { RecentCompanionDto } from '@/lib/api/schemas/live-sessions.schemas';
import type { ToolkitScoringDto } from '@/lib/api/schemas/toolkit.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { WhoPlaysSheet, type WhoPlaysGame } from '../WhoPlaysSheet';

const push = vi.fn();
vi.mock('next/navigation', () => ({
  useRouter: () => ({ push, replace: vi.fn(), back: vi.fn(), prefetch: vi.fn() }),
}));

vi.mock('@/actions/auth', () => ({ getCurrentUser: vi.fn() }));

const trackEvent = vi.hoisted(() => vi.fn());
vi.mock('@/lib/analytics/track-event', () => ({ trackEvent }));

vi.mock('@/lib/api', () => ({
  api: {
    liveSessions: { createSession: vi.fn(), getRecentCompanions: vi.fn() },
    gameToolkit: { getToolkitScoringByGame: vi.fn(), getToolkitScoringByPrivateGame: vi.fn() },
    sessions: { getQuota: vi.fn() },
  },
}));

const ME = {
  id: '11111111-1111-4111-8111-111111111111',
  email: 'aaron@example.com',
  displayName: 'Aaron',
  role: 'user',
};
const MARCO: RecentCompanionDto = {
  userId: '22222222-2222-4222-8222-222222222222',
  displayName: 'Marco',
  lastPlayedAt: '2026-12-10T18:00:00Z',
};
const GIULIA: RecentCompanionDto = {
  userId: null,
  displayName: 'Giulia',
  lastPlayedAt: '2026-12-02T20:00:00Z',
};

const CATALOG: WhoPlaysGame = { kind: 'catalog', id: 'game-1', title: 'Wingspan', tint: 'Bosco' };
const PRIVATE: WhoPlaysGame = { kind: 'private', id: 'private-1', title: 'Il mio gioco' };

const WINGSPAN_TOOLKITS: ToolkitScoringDto[] = [
  { isPublished: true, scoringTemplate: { dimensions: ['Uccelli', 'Uova'], defaultUnit: 'pt' } },
];

interface Mocks {
  createSession: Mock;
  getRecentCompanions: Mock;
  byGame: Mock;
  byPrivateGame: Mock;
  getQuota: Mock;
  getCurrentUser: Mock;
}

async function mocks(): Promise<Mocks> {
  const { api } = await import('@/lib/api');
  const { getCurrentUser } = await import('@/actions/auth');
  return {
    createSession: api.liveSessions.createSession as Mock,
    getRecentCompanions: api.liveSessions.getRecentCompanions as Mock,
    byGame: api.gameToolkit.getToolkitScoringByGame as Mock,
    byPrivateGame: api.gameToolkit.getToolkitScoringByPrivateGame as Mock,
    getQuota: api.sessions.getQuota as Mock,
    getCurrentUser: getCurrentUser as unknown as Mock,
  };
}

function renderSheet(game: WhoPlaysGame = CATALOG, initiallyOpen = true) {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
  const onOpenChange = vi.fn();
  const ui = (open: boolean): ReactElement => (
    <QueryClientProvider client={queryClient}>
      <WhoPlaysSheet open={open} onOpenChange={onOpenChange} game={game} />
    </QueryClientProvider>
  );
  const view = render(ui(initiallyOpen));
  return {
    onOpenChange,
    queryClient,
    rerender: (open: boolean) => view.rerender(ui(open)),
    unmount: () => view.unmount(),
    // A new mount, open, on the same cache: the game page opened again with `?play=1`.
    remountOpen: () => render(ui(true)),
  };
}

/** Il pulsante «Inizia la partita», premibile: l'utente e il punteggio di default sono arrivati. */
async function startButton(): Promise<HTMLElement> {
  const button = screen.getByRole('button', { name: /Inizia la partita/ });
  await waitFor(() => expect(button).toBeEnabled());
  return button;
}

function table(): HTMLElement {
  return screen.getByRole('list', { name: /Al tavolo/ });
}

/** I nomi al tavolo come li legge l'utente: l'host è «Tu». */
function seatedNames(): string[] {
  return within(table())
    .getAllByTestId('who-plays-player-name')
    .map(name => name.textContent ?? '');
}

async function addGuest(name: string): Promise<void> {
  const input = screen.getByRole('textbox', { name: /Nome dell'ospite/ });
  fireEvent.change(input, { target: { value: name } });
  fireEvent.click(screen.getByRole('button', { name: 'Aggiungi' }));
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

beforeEach(async () => {
  vi.clearAllMocks();
  const m = await mocks();
  m.getCurrentUser.mockResolvedValue({ success: true, user: ME });
  m.getRecentCompanions.mockResolvedValue([MARCO, GIULIA]);
  m.byGame.mockResolvedValue([]);
  m.byPrivateGame.mockResolvedValue([]);
  m.createSession.mockResolvedValue('live-1');
});

describe('WhoPlaysSheet — chi siede (#5315)', () => {
  it('the user is already at the table as the host, and cannot be taken away', async () => {
    renderSheet();

    expect(screen.getByRole('dialog', { name: 'Chi gioca a Wingspan?' })).toBeInTheDocument();
    await startButton();
    const host = within(table()).getAllByRole('listitem')[0]!;
    expect(host).toHaveTextContent('Tu');
    expect(host).toHaveTextContent('host');
    expect(within(host).queryByRole('button')).toBeNull();
  });

  it('a tap on a recent companion seats them, a second takes them away', async () => {
    renderSheet();
    await startButton();

    const marco = await screen.findByRole('button', { name: /Marco/, pressed: false });
    fireEvent.click(marco);
    expect(seatedNames()).toEqual(['Tu', 'Marco']);
    expect(screen.getByRole('button', { name: /Marco/, pressed: true })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Marco/, pressed: true }));
    expect(seatedNames()).toEqual(['Tu']);
  });

  it('a seated player is taken away with their own button', async () => {
    renderSheet();
    await startButton();
    await addGuest('Paolo');

    fireEvent.click(screen.getByRole('button', { name: 'Togli Paolo dal tavolo' }));

    expect(seatedNames()).toEqual(['Tu']);
  });

  // #5368: a companion with an account is asked to confirm; a guest is not, and the host is not asked.
  it('a companion with an account sits awaiting confirmation; a guest and the host do not', async () => {
    renderSheet();
    await startButton();

    fireEvent.click(await screen.findByRole('button', { name: /Marco/, pressed: false }));
    fireEvent.click(screen.getByRole('button', { name: /Giulia/, pressed: false }));
    await addGuest('Paolo');

    const [host, marco, giulia, paolo] = within(table()).getAllByRole('listitem');
    expect(marco).toHaveTextContent('in attesa di conferma');
    for (const row of [host!, giulia!, paolo!]) {
      expect(within(row).queryByTestId('who-plays-awaiting-confirmation')).toBeNull();
    }
  });

  it('a guest without an account sits by name, marked as a guest', async () => {
    renderSheet();
    await startButton();

    await addGuest('  Paolo ');

    expect(seatedNames()).toEqual(['Tu', 'Paolo']);
    const paolo = within(table()).getAllByRole('listitem')[1]!;
    expect(paolo).toHaveTextContent('ospite');
    expect(screen.getByRole('textbox', { name: /Nome dell'ospite/ })).toHaveValue('');
  });

  it.each([
    ['an empty name', '', "Scrivi il nome dell'ospite."],
    ['a name of spaces only', '    ', "Scrivi il nome dell'ospite."],
    [
      'the host’s name in another case',
      'AARON',
      "È il nome con cui siedi tu: aggiungi un'iniziale per distinguerlo.",
    ],
    ['a name over 50 characters', 'x'.repeat(51), 'Il nome può avere al massimo 50 caratteri.'],
  ])('refuses %s before sending, and says why', async (_label, name, message) => {
    renderSheet();
    await startButton();

    await addGuest(name);

    expect(screen.getByText(message)).toBeInTheDocument();
    expect(seatedNames()).toEqual(['Tu']);
  });

  it('the reason of a refused name goes away as soon as the name is typed again', async () => {
    renderSheet();
    await startButton();
    await addGuest('   ');
    expect(screen.getByText("Scrivi il nome dell'ospite.")).toBeInTheDocument();

    fireEvent.change(screen.getByRole('textbox', { name: /Nome dell'ospite/ }), {
      target: { value: 'P' },
    });

    expect(screen.queryByText("Scrivi il nome dell'ospite.")).toBeNull();
  });

  it('two companions with an account and the same name both sit: the server tells them apart', async () => {
    const m = await mocks();
    const otherMarco: RecentCompanionDto = {
      userId: '55555555-5555-4555-8555-555555555555',
      displayName: 'Marco',
      lastPlayedAt: '2026-12-01T18:00:00Z',
    };
    m.getRecentCompanions.mockResolvedValue([MARCO, otherMarco]);
    renderSheet();
    await startButton();

    const chips = await screen.findAllByRole('button', { name: /Marco/, pressed: false });
    fireEvent.click(chips[0]!);
    fireEvent.click(chips[1]!);

    // Both sit, each with the day that tells them apart (see «compagni con lo stesso nome» below).
    expect(seatedNames()).toEqual([
      'Tu',
      expect.stringMatching(/^Marco · /),
      expect.stringMatching(/^Marco · /),
    ]);
    expect(screen.queryByText("C'è già un giocatore con questo nome.")).toBeNull();
  });

  it('the sections are headings, and the recent companions a group named by theirs', async () => {
    renderSheet();
    await startButton();

    for (const name of [/Al tavolo/, /Compagni recenti/, /Un ospite senza account/]) {
      expect(screen.getByRole('heading', { level: 3, name })).toBeInTheDocument();
    }
    const group = await screen.findByRole('group', { name: 'Compagni recenti' });
    expect(within(group).getByRole('button', { name: /Marco/ })).toBeInTheDocument();
  });

  it('taking a player away moves the focus to the next one, then the one before, then the guest field', async () => {
    const user = userEvent.setup();
    renderSheet();
    await startButton();
    await addGuest('Paolo');
    await addGuest('Lia');
    await addGuest('Ugo');

    // The next one, not the one after it.
    await user.click(screen.getByRole('button', { name: 'Togli Paolo dal tavolo' }));
    expect(screen.getByRole('button', { name: 'Togli Lia dal tavolo' })).toHaveFocus();

    await user.click(screen.getByRole('button', { name: 'Togli Ugo dal tavolo' }));
    expect(screen.getByRole('button', { name: 'Togli Lia dal tavolo' })).toHaveFocus();

    await user.click(screen.getByRole('button', { name: 'Togli Lia dal tavolo' }));
    expect(screen.getByRole('textbox', { name: /Nome dell'ospite/ })).toHaveFocus();
  });

  it('refuses a guest named as a seated companion, ignoring case', async () => {
    renderSheet();
    await startButton();
    fireEvent.click(await screen.findByRole('button', { name: /Marco/, pressed: false }));

    await addGuest('marco');

    expect(screen.getByText("C'è già un giocatore con questo nome.")).toBeInTheDocument();
    expect(seatedNames()).toEqual(['Tu', 'Marco']);
  });

  it('seats ten players, host included, and not an eleventh', async () => {
    renderSheet();
    await startButton();
    for (let i = 2; i <= 10; i++) await addGuest(`Ospite ${i}`);
    expect(seatedNames()).toHaveLength(10);

    await addGuest('Ospite 11');
    expect(screen.getByText('Al tavolo ci stanno al massimo 10 giocatori.')).toBeInTheDocument();
    fireEvent.click(await screen.findByRole('button', { name: /Marco/, pressed: false }));

    expect(seatedNames()).toHaveLength(10);
    expect(seatedNames()).not.toContain('Marco');
  });
});

/**
 * Il nome del profilo non è unico (decisione 6 del piano, 2026-12-13): due chip, o due posti, possono dire «Marco».
 * Chi condivide il nome con un altro porta il giorno dell'ultima partita insieme, visibile e nel nome accessibile; gli
 * altri restano come sono, e al server va il nome di sempre. «Ora» la fissa `vi.setSystemTime` (solo `Date`), e gli
 * istanti sono a mezzogiorno UTC: il giorno è lo stesso in ogni fuso da UTC−11 a UTC+11.
 */
describe('WhoPlaysSheet — compagni con lo stesso nome (#5315)', () => {
  const MARCO_A: RecentCompanionDto = {
    userId: '22222222-2222-4222-8222-222222222222',
    displayName: 'Marco',
    lastPlayedAt: '2026-12-10T12:00:00Z',
  };
  const MARCO_B: RecentCompanionDto = {
    userId: '55555555-5555-4555-8555-555555555555',
    displayName: ' marco ',
    lastPlayedAt: '2026-12-01T12:00:00Z',
  };
  const GIULIA_ON: RecentCompanionDto = { ...GIULIA, lastPlayedAt: '2026-12-02T12:00:00Z' };

  beforeEach(async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-13T12:00:00Z'));
    (await mocks()).getRecentCompanions.mockResolvedValue([MARCO_A, GIULIA_ON, MARCO_B]);
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('the chips with the same name carry the day of the last game together; the others do not change', async () => {
    renderSheet();
    await startButton();

    const group = await screen.findByRole('group', { name: 'Compagni recenti' });
    const [first, second, third] = within(group).getAllByRole('button');
    // What the chip shows (the initials are hidden from the accessible name, not from the eye)...
    expect(first).toHaveTextContent(/Marco · 10 dic$/);
    expect(second).toHaveTextContent(/Giulia$/);
    expect(second).not.toHaveTextContent('·');
    expect(third).toHaveTextContent(/marco · 1 dic$/);
    // ...and what a screen reader hears: two different companions.
    expect(first).toHaveAccessibleName('Marco · 10 dic');
    expect(second).toHaveAccessibleName('Giulia');
    expect(third).toHaveAccessibleName('marco · 1 dic');
  });

  // jsdom draws nothing: what is asserted is the rule the browser applies. In a chip the day is inline text, and next
  // to a long name it broke across lines («· 28 nov» on one, «2025» on the next): it stays in one piece, in a chip and
  // in a seat, and the line breaks before it.
  it('the day of a namesake is never cut across lines, in a chip or in a seat', async () => {
    renderSheet();
    await startButton();

    const group = await screen.findByRole('group', { name: 'Compagni recenti' });
    expect(within(group).getByText('· 10 dic')).toHaveClass('whitespace-nowrap');
    fireEvent.click(within(group).getByRole('button', { name: 'Marco · 10 dic', pressed: false }));
    fireEvent.click(within(group).getByRole('button', { name: 'marco · 1 dic', pressed: false }));

    const days = screen.getAllByText(/^· (10|1) dic$/);
    // Two chips and two seats.
    expect(days).toHaveLength(4);
    for (const day of days) expect(day).toHaveClass('whitespace-nowrap');
  });

  it('a companion with a name of their own has no day, even sitting', async () => {
    (await mocks()).getRecentCompanions.mockResolvedValue([MARCO_A, GIULIA_ON]);
    renderSheet();
    await startButton();

    fireEvent.click(await screen.findByRole('button', { name: 'Marco', pressed: false }));

    expect(seatedNames()).toEqual(['Tu', 'Marco']);
    expect(screen.getByRole('button', { name: 'Togli Marco dal tavolo' })).toBeInTheDocument();
  });

  it('two seats with the same name: each says its day, and its ✕ takes away that one', async () => {
    renderSheet();
    await startButton();

    fireEvent.click(await screen.findByRole('button', { name: 'Marco · 10 dic', pressed: false }));
    // One Marco at the table: the seat is «Marco», as the table has no other.
    expect(seatedNames()).toEqual(['Tu', 'Marco']);
    fireEvent.click(screen.getByRole('button', { name: 'marco · 1 dic', pressed: false }));

    expect(seatedNames()).toEqual(['Tu', 'Marco · 10 dic', 'marco · 1 dic']);
    fireEvent.click(screen.getByRole('button', { name: 'Togli Marco · 10 dic dal tavolo' }));

    expect(seatedNames()).toEqual(['Tu', 'marco']);
    expect(
      screen.getByRole('button', { name: 'marco · 1 dic', pressed: true })
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Marco · 10 dic', pressed: false })
    ).toBeInTheDocument();
  });

  it('the names sent to the server do not change', async () => {
    const m = await mocks();
    renderSheet();
    await startButton();
    fireEvent.click(await screen.findByRole('button', { name: 'Marco · 10 dic', pressed: false }));
    fireEvent.click(screen.getByRole('button', { name: 'marco · 1 dic', pressed: false }));

    fireEvent.click(await startButton());

    await waitFor(() => expect(m.createSession).toHaveBeenCalledTimes(1));
    expect(m.createSession.mock.calls[0]![0].initialPlayers).toEqual([
      { displayName: 'Aaron', userId: ME.id },
      { displayName: 'Marco', userId: MARCO_A.userId },
      { displayName: 'marco', userId: MARCO_B.userId },
    ]);
  });
});

describe('WhoPlaysSheet — il punteggio (#5315)', () => {
  it('closed, it shows the scoring template of the game’s toolkit', async () => {
    const m = await mocks();
    m.byGame.mockResolvedValue(WINGSPAN_TOOLKITS);
    renderSheet();

    const scoring = await screen.findByRole('button', { name: /Punteggio.*Uccelli, Uova/ });
    expect(scoring).toHaveAttribute('aria-expanded', 'false');
    expect(m.byGame).toHaveBeenCalledWith('game-1');
  });

  // The private game's toolkit is configured on its own page (an AI suggestion sets the scoring template): the sheet
  // reopened afterwards proposes the new template, not the one it read before.
  it('reopened, it reads the toolkit again, and starts only with what it read now', async () => {
    const m = await mocks();
    const view = renderSheet();
    expect(await screen.findByRole('button', { name: /Punteggio.*Punti/ })).toBeInTheDocument();
    view.rerender(false);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    const toolkits = deferred<ToolkitScoringDto[]>();
    m.byGame.mockReturnValue(toolkits.promise);
    view.rerender(true);

    // The template read before is not offered while the new read is out.
    await waitFor(() => expect(m.byGame).toHaveBeenCalledTimes(2));
    expect(screen.getByRole('button', { name: /Inizia la partita/ })).toBeDisabled();
    await act(async () => toolkits.resolve(WINGSPAN_TOOLKITS));

    expect(
      await screen.findByRole('button', { name: /Punteggio.*Uccelli, Uova/ })
    ).toBeInTheDocument();
    fireEvent.click(await startButton());
    await waitFor(() => expect(m.createSession).toHaveBeenCalledTimes(1));
    expect(m.createSession.mock.calls[0]![0]).toMatchObject({
      scoringDimensions: ['Uccelli', 'Uova'],
    });
  });

  it('mounted open on a template in the cache (the page opened with ?play=1), it reads the toolkit again', async () => {
    const m = await mocks();
    const view = renderSheet();
    expect(await screen.findByRole('button', { name: /Punteggio.*Punti/ })).toBeInTheDocument();
    view.unmount();

    m.byGame.mockResolvedValue(WINGSPAN_TOOLKITS);
    view.remountOpen();

    expect(
      await screen.findByRole('button', { name: /Punteggio.*Uccelli, Uova/ })
    ).toBeInTheDocument();
    expect(m.byGame).toHaveBeenCalledTimes(2);
  });

  it('closed, without a toolkit it shows «Punti»', async () => {
    renderSheet();
    await startButton();

    expect(screen.getByRole('button', { name: /Punteggio.*Punti/ })).toBeInTheDocument();
  });

  it('a private game reads the toolkit of the private game', async () => {
    const m = await mocks();
    m.byPrivateGame.mockResolvedValue([
      { isPublished: false, scoringTemplate: { dimensions: ['Monete'], defaultUnit: 'oro' } },
    ]);
    renderSheet(PRIVATE);

    expect(await screen.findByRole('button', { name: /Punteggio.*Monete/ })).toBeInTheDocument();
    expect(m.byPrivateGame).toHaveBeenCalledWith('private-1');
    expect(m.byGame).not.toHaveBeenCalled();
  });

  it('while the toolkit is read the game cannot start, so it never starts with a default it is about to replace', async () => {
    const m = await mocks();
    const toolkits = deferred<ToolkitScoringDto[]>();
    m.byGame.mockReturnValue(toolkits.promise);
    renderSheet();
    const start = screen.getByRole('button', { name: /Inizia la partita/ });
    // The user is known (the table takes guests): only the toolkit keeps the button off.
    await waitFor(() =>
      expect(screen.getByRole('textbox', { name: /Nome dell'ospite/ })).toBeEnabled()
    );

    expect(start).toBeDisabled();
    // Closed, the entry does not show a default it is about to replace.
    const scoring = screen.getByRole('button', { name: /Punteggio/ });
    expect(scoring).toHaveTextContent('…');
    expect(scoring).not.toHaveTextContent('Punti');
    await act(async () => toolkits.resolve(WINGSPAN_TOOLKITS));

    fireEvent.click(await startButton());
    await waitFor(() => expect(m.createSession).toHaveBeenCalledTimes(1));
    expect(m.createSession.mock.calls[0]![0]).toMatchObject({
      scoringDimensions: ['Uccelli', 'Uova'],
      dimensionUnits: { Uccelli: 'pt', Uova: 'pt' },
    });
  });

  it('a toolkit that cannot be read leaves «Punti», and the game can still start', async () => {
    const m = await mocks();
    m.byGame.mockRejectedValue(new Error('boom'));
    renderSheet();

    await startButton();
    expect(screen.getByRole('button', { name: /Punteggio.*Punti/ })).toBeInTheDocument();
  });

  it('open, the entries are a list to edit; the game starts with them', async () => {
    const m = await mocks();
    m.byGame.mockResolvedValue(WINGSPAN_TOOLKITS);
    renderSheet();
    await startButton();

    fireEvent.click(screen.getByRole('button', { name: /Punteggio/ }));
    expect(screen.getByRole('button', { name: /Punteggio/ })).toHaveAttribute(
      'aria-expanded',
      'true'
    );
    expect(screen.getByText(/dal toolkit/)).toBeInTheDocument();

    fireEvent.change(screen.getByRole('textbox', { name: 'Nome della voce 2' }), {
      target: { value: 'Bonus' },
    });
    fireEvent.click(screen.getByRole('button', { name: /Aggiungi una voce/ }));
    fireEvent.change(screen.getByRole('textbox', { name: 'Nome della voce 3' }), {
      target: { value: 'Uova' },
    });
    fireEvent.change(screen.getByRole('textbox', { name: 'Unità della voce 3' }), {
      target: { value: 'uova' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Togli la voce 1' }));
    expect(screen.queryByText(/dal toolkit/)).toBeNull();

    fireEvent.click(await startButton());

    await waitFor(() => expect(m.createSession).toHaveBeenCalledTimes(1));
    expect(m.createSession.mock.calls[0]![0]).toMatchObject({
      scoringDimensions: ['Bonus', 'Uova'],
      dimensionUnits: { Bonus: 'pt', Uova: 'uova' },
    });
  });

  it('an entry added by hand counts in «pts» until its unit is changed', async () => {
    const m = await mocks();
    renderSheet();
    await startButton();

    fireEvent.click(screen.getByRole('button', { name: /Punteggio/ }));
    fireEvent.click(screen.getByRole('button', { name: /Aggiungi una voce/ }));
    fireEvent.change(screen.getByRole('textbox', { name: 'Nome della voce 2' }), {
      target: { value: 'Bonus' },
    });
    expect(screen.getByRole('textbox', { name: 'Unità della voce 2' })).toHaveValue('pts');
    fireEvent.click(await startButton());

    await waitFor(() => expect(m.createSession).toHaveBeenCalledTimes(1));
    expect(m.createSession.mock.calls[0]![0]).toMatchObject({
      scoringDimensions: ['Punti', 'Bonus'],
      dimensionUnits: { Punti: 'pts', Bonus: 'pts' },
    });
  });

  it('taking an entry away moves the focus to the name of the entry now in its place', async () => {
    const user = userEvent.setup();
    const m = await mocks();
    m.byGame.mockResolvedValue([
      {
        isPublished: true,
        scoringTemplate: { dimensions: ['Uccelli', 'Uova', 'Bonus'], defaultUnit: 'pt' },
      },
    ]);
    renderSheet();
    await startButton();
    fireEvent.click(screen.getByRole('button', { name: /Punteggio/ }));

    await user.click(screen.getByRole('button', { name: 'Togli la voce 1' }));
    expect(screen.getByRole('textbox', { name: 'Nome della voce 1' })).toHaveValue('Uova');
    expect(screen.getByRole('textbox', { name: 'Nome della voce 1' })).toHaveFocus();

    await user.click(screen.getByRole('button', { name: 'Togli la voce 2' }));
    expect(screen.getByRole('textbox', { name: 'Nome della voce 1' })).toHaveFocus();
  });

  it('the last entry cannot be taken away, and there is no eleventh entry', async () => {
    renderSheet();
    await startButton();

    fireEvent.click(screen.getByRole('button', { name: /Punteggio/ }));
    expect(screen.getByRole('button', { name: 'Togli la voce 1' })).toBeDisabled();

    const add = screen.getByRole('button', { name: /Aggiungi una voce/ });
    for (let i = 2; i <= 10; i++) fireEvent.click(add);

    expect(screen.getAllByRole('textbox', { name: /^Nome della voce/ })).toHaveLength(10);
    expect(add).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Togli la voce 1' })).toBeEnabled();
  });

  it('two entries with the same name stop the start and say why', async () => {
    renderSheet();
    const start = await startButton();

    fireEvent.click(screen.getByRole('button', { name: /Punteggio/ }));
    fireEvent.click(screen.getByRole('button', { name: /Aggiungi una voce/ }));
    fireEvent.change(screen.getByRole('textbox', { name: 'Nome della voce 2' }), {
      target: { value: 'punti' },
    });

    expect(screen.getByText('Due voci hanno lo stesso nome.')).toBeInTheDocument();
    expect(start).toBeDisabled();
  });
});

describe('WhoPlaysSheet — «Inizia la partita» (#5315)', () => {
  it('creates, seats and starts in one request, then goes to the live game', async () => {
    const m = await mocks();
    renderSheet();
    await startButton();
    fireEvent.click(await screen.findByRole('button', { name: /Marco/, pressed: false }));
    fireEvent.click(screen.getByRole('button', { name: /Giulia/, pressed: false }));
    await addGuest('Paolo');

    fireEvent.click(await startButton());

    await waitFor(() => expect(push).toHaveBeenCalledWith('/sessions/live-1/live'));
    expect(m.createSession).toHaveBeenCalledTimes(1);
    expect(m.createSession).toHaveBeenCalledWith({
      gameName: 'Wingspan',
      gameId: 'game-1',
      initialPlayers: [
        { displayName: 'Aaron', userId: ME.id },
        { displayName: 'Marco', userId: MARCO.userId },
        { displayName: 'Giulia' },
        { displayName: 'Paolo' },
      ],
      startImmediately: true,
      scoringDimensions: ['Punti'],
      dimensionUnits: { Punti: 'pts' },
    });
  });

  it('a private game starts with privateGameId', async () => {
    const m = await mocks();
    renderSheet(PRIVATE);

    fireEvent.click(await startButton());

    await waitFor(() => expect(m.createSession).toHaveBeenCalledTimes(1));
    const request = m.createSession.mock.calls[0]![0] as Record<string, unknown>;
    expect(request).toMatchObject({ gameName: 'Il mio gioco', privateGameId: 'private-1' });
    expect(request).not.toHaveProperty('gameId');
  });

  it('a game that started counts in the flywheel, step 5 (session_created), with the players at the table', async () => {
    renderSheet();
    await startButton();
    fireEvent.click(await screen.findByRole('button', { name: /Marco/, pressed: false }));
    await addGuest('Paolo');

    fireEvent.click(await startButton());

    await waitFor(() => expect(push).toHaveBeenCalledWith('/sessions/live-1/live'));
    expect(trackEvent).toHaveBeenCalledTimes(1);
    expect(trackEvent).toHaveBeenCalledWith('flywheel_session_created', {
      gameId: 'game-1',
      playerCount: 3,
    });
  });

  it('a tracker that throws does not undo a game that started: it goes to the game, once, with no error', async () => {
    const m = await mocks();
    trackEvent.mockImplementationOnce(() => {
      throw new Error('analytics down');
    });
    renderSheet();
    const button = await startButton();

    fireEvent.click(button);

    await waitFor(() => expect(push).toHaveBeenCalledWith('/sessions/live-1/live'));
    expect(push).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    // The guard stays up: a second tap sends nothing, the game exists already.
    expect(button).toBeDisabled();
    fireEvent.click(button);
    expect(m.createSession).toHaveBeenCalledTimes(1);
  });

  it('a game that did not start does not count in the flywheel', async () => {
    const m = await mocks();
    m.createSession.mockRejectedValueOnce(new ApiError({ message: 'boom', statusCode: 500 }));
    renderSheet();

    fireEvent.click(await startButton());

    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(trackEvent).not.toHaveBeenCalled();
  });

  it('after the first tap the button is disabled, and a second tap sends no second request', async () => {
    const m = await mocks();
    const pending = deferred<string>();
    m.createSession.mockReturnValue(pending.promise);
    renderSheet();
    const start = await startButton();

    fireEvent.click(start);
    expect(start).toBeDisabled();
    fireEvent.click(start);

    expect(m.createSession).toHaveBeenCalledTimes(1);
    await act(async () => pending.resolve('live-1'));
    expect(push).toHaveBeenCalledTimes(1);
  });

  it('two taps in the same tick, before the button is disabled, send one request', async () => {
    const m = await mocks();
    const pending = deferred<string>();
    m.createSession.mockReturnValue(pending.promise);
    renderSheet();
    const start = await startButton();

    act(() => {
      start.click();
      start.click();
    });

    expect(m.createSession).toHaveBeenCalledTimes(1);
    await act(async () => pending.resolve('live-1'));
  });

  it('while the request is out the sheet does not close: not with Esc, not with its ✕', async () => {
    const user = userEvent.setup();
    const m = await mocks();
    const pending = deferred<string>();
    m.createSession.mockReturnValue(pending.promise);
    const { onOpenChange } = renderSheet();

    fireEvent.click(await startButton());
    await user.keyboard('{Escape}');
    expect(screen.getByRole('button', { name: 'Chiudi' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Chiudi' }));

    expect(onOpenChange).not.toHaveBeenCalledWith(false);
    await act(async () => pending.resolve('live-1'));
  });

  it('closed and reopened by the page while the request is out, a tap sends no second request', async () => {
    const m = await mocks();
    const pending = deferred<string>();
    m.createSession.mockReturnValue(pending.promise);
    const view = renderSheet();
    fireEvent.click(await startButton());

    view.rerender(false);
    view.rerender(true);
    const start = await screen.findByRole('button', { name: /Inizia la partita/ });
    expect(start).toBeDisabled();
    act(() => start.click());

    expect(m.createSession).toHaveBeenCalledTimes(1);
    await act(async () => pending.resolve('live-1'));
    expect(push).toHaveBeenCalledTimes(1);
  });

  it('while the request is out the table cannot change: it is the table being created', async () => {
    const m = await mocks();
    const pending = deferred<string>();
    m.createSession.mockReturnValue(pending.promise);
    renderSheet();
    await startButton();
    await addGuest('Paolo');

    fireEvent.click(await startButton());

    expect(screen.getByRole('button', { name: /Marco/ })).toBeDisabled();
    expect(screen.getByRole('textbox', { name: /Nome dell'ospite/ })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Aggiungi' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Togli Paolo dal tavolo' })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Punteggio/ })).toBeDisabled();
    await act(async () => pending.reject(new Error('boom')));
    expect(screen.getByRole('button', { name: 'Togli Paolo dal tavolo' })).toBeEnabled();
    expect(screen.getByRole('button', { name: /Punteggio/ })).toBeEnabled();
  });

  // The active games are read by the dashboard and the play panel, the game in progress by the bar of every page (#5464),
  // the library home by the «in corso» of a card, and the companions by this sheet when it opens again: none would show
  // the new game until a window focus.
  it('a game that started: the active games, the bar, the home and the recent companions are read again', async () => {
    const { queryClient } = renderSheet();
    const invalidate = vi.spyOn(queryClient, 'invalidateQueries');

    fireEvent.click(await startButton());

    await waitFor(() => expect(push).toHaveBeenCalledWith('/sessions/live-1/live'));
    expect(invalidate).toHaveBeenCalledWith({ queryKey: sessionsKeys.active() });
    expect(invalidate).toHaveBeenCalledWith({ queryKey: inProgressLiveSessionKey });
    expect(invalidate).toHaveBeenCalledWith({ queryKey: libraryHomeKey });
    expect(invalidate).toHaveBeenCalledWith({ queryKey: recentCompanionsKeys.all });
  });

  // A companion deleted their account while the list was in the cache: the server refuses the seat (422).
  it('a seat whose account is gone: it says so, reads the companions again, and does not leave', async () => {
    const m = await mocks();
    m.createSession.mockRejectedValue(
      new ApiError({ message: 'x', statusCode: 422, code: 'player_not_found' })
    );
    renderSheet();
    await startButton();
    fireEvent.click(await screen.findByRole('button', { name: /Marco/, pressed: false }));
    expect(m.getRecentCompanions).toHaveBeenCalledTimes(1);

    fireEvent.click(await startButton());

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Uno dei giocatori non ha più un account: toglilo dal tavolo e riprova.'
    );
    await waitFor(() => expect(m.getRecentCompanions).toHaveBeenCalledTimes(2));
    expect(push).not.toHaveBeenCalled();
  });

  it('the quota refused with one game in progress: the singular', async () => {
    const m = await mocks();
    m.createSession.mockRejectedValue(
      new ApiError({ message: 'x', statusCode: 400, code: 'quota_exceeded' })
    );
    m.getQuota.mockResolvedValue({
      currentSessions: 1,
      maxSessions: 1,
      remainingSlots: 0,
      canCreateNew: false,
      isUnlimited: false,
      userTier: 'free',
    });
    renderSheet();

    fireEvent.click(await startButton());

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Hai già una partita in corso');
    expect(alert).not.toHaveTextContent('1 partite');
  });

  it('the quota refused: the sheet says so with the numbers of the plan, and does not leave', async () => {
    const m = await mocks();
    m.createSession.mockRejectedValue(
      new ApiError({ message: 'Session limit reached', statusCode: 400, code: 'quota_exceeded' })
    );
    m.getQuota.mockResolvedValue({
      currentSessions: 3,
      maxSessions: 3,
      remainingSlots: 0,
      canCreateNew: false,
      isUnlimited: false,
      userTier: 'free',
    });
    renderSheet();

    fireEvent.click(await startButton());

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Hai già 3 partite in corso');
    expect(alert).toHaveTextContent('È il limite del piano gratuito.');
    // #5397 (#5286): what to do now, and no plan to buy. The only way out is the user's own sessions.
    expect(alert).toHaveTextContent(/Chiudine una per iniziarne un'altra\.\s*Le tue partite/);
    expect(alert.textContent).not.toMatch(/premium|piani|acquist|abbonament/i);
    const links = within(alert).getAllByRole('link');
    expect(links).toHaveLength(1);
    expect(links[0]).toHaveAccessibleName(/Le tue partite/);
    expect(links[0]).toHaveAttribute('href', '/sessions');
    expect(m.getQuota).toHaveBeenCalledWith(ME.id);
    expect(push).not.toHaveBeenCalled();
    expect(screen.getByRole('button', { name: /Inizia la partita/ })).toBeEnabled();
  });

  it('the quota refused on a paid plan: it does not say «piano gratuito»', async () => {
    const m = await mocks();
    m.createSession.mockRejectedValue(
      new ApiError({ message: 'x', statusCode: 400, code: 'quota_exceeded' })
    );
    m.getQuota.mockResolvedValue({
      currentSessions: 10,
      maxSessions: 10,
      remainingSlots: 0,
      canCreateNew: false,
      isUnlimited: false,
      userTier: 'normal',
    });
    renderSheet();

    fireEvent.click(await startButton());

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Hai già 10 partite in corso');
    expect(alert).toHaveTextContent('È il limite del tuo piano.');
    expect(alert).not.toHaveTextContent('gratuito');
  });

  it('the quota refused and its numbers unreadable: the quota message without numbers', async () => {
    const m = await mocks();
    m.createSession.mockRejectedValue(
      new ApiError({ message: 'x', statusCode: 400, code: 'quota_exceeded' })
    );
    m.getQuota.mockRejectedValue(new Error('down'));
    renderSheet();

    fireEvent.click(await startButton());

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Hai raggiunto il limite di partite in corso');
    expect(alert).toHaveTextContent(/Chiudine una per iniziarne un'altra\.\s*Le tue partite/);
    expect(alert.textContent).not.toMatch(/premium|piani|acquist|abbonament/i);
  });

  it('the quota refused and a quota answer without sessions (the 401 placeholder): no «0 partite»', async () => {
    const m = await mocks();
    m.createSession.mockRejectedValue(
      new ApiError({ message: 'x', statusCode: 400, code: 'quota_exceeded' })
    );
    m.getQuota.mockResolvedValue({
      currentSessions: 0,
      maxSessions: 1,
      remainingSlots: 1,
      canCreateNew: true,
      isUnlimited: false,
      userTier: 'free',
    });
    renderSheet();

    fireEvent.click(await startButton());

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Hai raggiunto il limite di partite in corso');
    expect(alert).not.toHaveTextContent('0 partite');
  });

  it('any other error: a generic message, no navigation, and the button can be pressed again', async () => {
    const m = await mocks();
    // The text speaks of a limit, the code does not: the sheet reads the code.
    m.createSession.mockRejectedValueOnce(
      new ApiError({ message: 'Session limit reached', statusCode: 400, code: 'domain_error' })
    );
    renderSheet();

    fireEvent.click(await startButton());

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Non è stato possibile iniziare la partita. Riprova.');
    expect(alert).not.toHaveTextContent('partite in corso');
    expect(m.getQuota).not.toHaveBeenCalled();
    expect(push).not.toHaveBeenCalled();

    fireEvent.click(await startButton());
    await waitFor(() => expect(m.createSession).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(push).toHaveBeenCalledWith('/sessions/live-1/live'));
  });

  it('trying again clears the reason of the attempt before', async () => {
    const m = await mocks();
    const retry = deferred<string>();
    m.createSession
      .mockRejectedValueOnce(new ApiError({ message: 'x', statusCode: 500, code: 'boom' }))
      .mockReturnValueOnce(retry.promise);
    renderSheet();

    fireEvent.click(await startButton());
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    fireEvent.click(await startButton());

    expect(screen.queryByRole('alert')).toBeNull();
    await act(async () => retry.resolve('live-1'));
  });
});

describe('WhoPlaysSheet — il resto (#5315)', () => {
  it('«Programma per un altro giorno» opens a game night with this game', async () => {
    renderSheet();
    await startButton();

    expect(screen.getByRole('link', { name: /Programma per un altro giorno/ })).toHaveAttribute(
      'href',
      '/game-nights/new?gameId=game-1'
    );
  });

  it('a private game has no «Programma per un altro giorno»: the night wizard cannot offer it', async () => {
    renderSheet(PRIVATE);
    await startButton();

    expect(screen.queryByRole('link', { name: /Programma per un altro giorno/ })).toBeNull();
  });

  it('opens with the focus on the sheet, and Esc closes it', async () => {
    const user = userEvent.setup();
    const { onOpenChange } = renderSheet();
    await startButton();

    expect(screen.getByRole('dialog')).toHaveFocus();
    await user.keyboard('{Escape}');

    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it('the close button closes it', async () => {
    const { onOpenChange } = renderSheet();

    fireEvent.click(screen.getByRole('button', { name: 'Chiudi' }));

    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it('reopened, the table starts again from the host alone', async () => {
    const view = renderSheet();
    await startButton();
    await addGuest('Paolo');

    view.rerender(false);
    view.rerender(true);

    await startButton();
    expect(seatedNames()).toEqual(['Tu']);
  });

  it('reads nothing while closed, and the companions and the toolkit once open', async () => {
    const m = await mocks();
    const view = renderSheet(CATALOG, false);

    expect(screen.queryByRole('dialog')).toBeNull();
    expect(m.getRecentCompanions).not.toHaveBeenCalled();
    expect(m.byGame).not.toHaveBeenCalled();

    view.rerender(true);

    await startButton();
    expect(m.getRecentCompanions).toHaveBeenCalledTimes(1);
    expect(m.byGame).toHaveBeenCalledTimes(1);
  });
});
