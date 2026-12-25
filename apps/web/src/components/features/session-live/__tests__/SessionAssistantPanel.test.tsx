/**
 * SessionAssistantPanel — #4238 A4 (#4373).
 *
 * The rules under test come from the reviews of A3 (#4297, #4301):
 *   - after a reload, the conversation and the open cards come back from the panel read;
 *   - proposals are confirmed one at a time;
 *   - the first `status` of a turn expires the cards still Pending from earlier turns;
 *   - a closed card (Stale, Failed, …) says why and cannot be confirmed.
 */

import type { ReactNode } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { IntlProvider } from 'react-intl';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { ApiError, RateLimitError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';
import type {
  AssistantProposalDto,
  AssistantTurnEvent,
  SessionAssistantPanelDto,
  UndoScoreRequest,
} from '@/lib/api/schemas/live-sessions.schemas';
import { localTimeOf } from '@/lib/tier-limit';
import itMessages from '@/locales/it.json';

import { SessionAssistantPanel } from '../assistant/SessionAssistantPanel';

// ─── Mocks ────────────────────────────────────────────────────────────────────

const getAssistant =
  vi.fn<(sessionId: string, language?: string) => Promise<SessionAssistantPanelDto>>();
const confirmAssistantProposal =
  vi.fn<
    (sessionId: string, proposalId: string, points?: number) => Promise<AssistantProposalDto>
  >();
const rejectAssistantProposal =
  vi.fn<(sessionId: string, proposalId: string) => Promise<AssistantProposalDto>>();
const undoScore = vi.fn<(sessionId: string, request: UndoScoreRequest) => Promise<void>>();

vi.mock('@/lib/api', () => ({
  api: {
    liveSessions: {
      getAssistant: (sessionId: string, language?: string) => getAssistant(sessionId, language),
      confirmAssistantProposal: (sessionId: string, proposalId: string, points?: number) =>
        confirmAssistantProposal(sessionId, proposalId, points),
      rejectAssistantProposal: (sessionId: string, proposalId: string) =>
        rejectAssistantProposal(sessionId, proposalId),
      undoScore: (sessionId: string, request: UndoScoreRequest) => undoScore(sessionId, request),
    },
    // #4411: the sources card mounts the PDF page viewer, which reads the download url.
    pdf: { getPdfDownloadUrl: (id: string) => `/api/v1/pdfs/${id}/download` },
  },
}));

const askSessionAssistant =
  vi.fn<
    (sessionId: string, question: string, language?: string) => AsyncGenerator<AssistantTurnEvent>
  >();

vi.mock('@/lib/session-live/assistant-stream', () => ({
  askSessionAssistant: (sessionId: string, question: string, language?: string) =>
    askSessionAssistant(sessionId, question, language),
}));

// ─── Helpers ──────────────────────────────────────────────────────────────────

function flattenMessages(obj: Record<string, unknown>, prefix = ''): Record<string, string> {
  return Object.entries(obj).reduce<Record<string, string>>((acc, [key, val]) => {
    const fullKey = prefix ? `${prefix}.${key}` : key;
    if (typeof val === 'string') acc[fullKey] = val;
    else if (typeof val === 'object' && val !== null)
      Object.assign(acc, flattenMessages(val as Record<string, unknown>, fullKey));
    return acc;
  }, {});
}

const FLAT_IT = flattenMessages(itMessages as Record<string, unknown>);

function renderPanel(
  props: { gameId?: string | null } = {},
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
) {
  function Wrapper({ children }: { children: ReactNode }) {
    return (
      <QueryClientProvider client={client}>
        <IntlProvider locale="it" messages={FLAT_IT}>
          {children}
        </IntlProvider>
      </QueryClientProvider>
    );
  }
  return render(<SessionAssistantPanel sessionId="live-1" {...props} />, { wrapper: Wrapper });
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

function proposal(overrides: Partial<AssistantProposalDto> = {}): AssistantProposalDto {
  return {
    id: 'p1',
    kind: 'Score',
    status: 'Pending',
    messageId: 'm2',
    playerId: 'marco',
    playerName: 'Marco',
    dimension: 'punti',
    round: 1,
    points: 5,
    cellValueBefore: 0,
    resultingValue: 5,
    expectedTurnIndex: null,
    confirmedPoints: null,
    failureCode: null,
    summary: '+5 punti a Marco, round 1',
    ...overrides,
  };
}

function panel(overrides: Partial<SessionAssistantPanelDto> = {}): SessionAssistantPanelDto {
  return {
    availability: { enabled: true, code: null },
    messages: [
      { id: 'm1', role: 'user', content: 'Marco fa 5 punti', createdAt: '2026-10-14T10:00:00Z' },
      {
        id: 'm2',
        role: 'assistant',
        content: 'Ecco la proposta.',
        createdAt: '2026-10-14T10:00:01Z',
      },
    ],
    proposals: [proposal()],
    ...overrides,
  };
}

const cards = () => screen.queryAllByRole('article');
const confirmButtonOf = (card: HTMLElement) =>
  within(card).queryByRole('button', { name: 'Conferma' });

/** A turn that yields the given events, then waits for `release` before ending. */
function heldTurn(events: AssistantTurnEvent[], release: Promise<void>) {
  return async function* turn(): AsyncGenerator<AssistantTurnEvent> {
    for (const event of events) yield event;
    await release;
  };
}

async function ask(question: string) {
  const input = screen.getByRole('textbox', { name: "Domanda all'assistente" });
  fireEvent.change(input, { target: { value: question } });
  fireEvent.click(screen.getByRole('button', { name: 'Invia' }));
}

beforeEach(() => {
  getAssistant.mockReset();
  confirmAssistantProposal.mockReset();
  rejectAssistantProposal.mockReset();
  undoScore.mockReset();
  askSessionAssistant.mockReset();
});

// ─── Tests ────────────────────────────────────────────────────────────────────

describe('SessionAssistantPanel (#4373)', () => {
  it('after a reload, shows the conversation and the open card under its answer', async () => {
    getAssistant.mockResolvedValue(panel());

    renderPanel();

    expect(await screen.findByText('Marco fa 5 punti')).toBeInTheDocument();
    const answer = screen.getByText('Ecco la proposta.').closest('li')!;
    const card = within(answer).getByRole('article');
    expect(card).toHaveAttribute('data-status', 'Pending');
    expect(within(card).getByText('+5 punti a Marco, round 1')).toBeInTheDocument();
    expect(within(card).getByText('Da 0 a 5 alla conferma')).toBeInTheDocument();
    expect(confirmButtonOf(card)).toBeEnabled();
    expect(getAssistant).toHaveBeenCalledWith('live-1', 'it');
  });

  it('confirms one card at a time: a second confirmation does not start while the first is in flight', async () => {
    getAssistant.mockResolvedValue(
      panel({
        proposals: [
          proposal({ id: 'p1' }),
          proposal({ id: 'p2', kind: 'AdvanceTurn', playerName: null }),
        ],
      })
    );
    const first = deferred<AssistantProposalDto>();
    confirmAssistantProposal.mockReturnValueOnce(first.promise);

    renderPanel();
    await waitFor(() => expect(cards()).toHaveLength(2));
    const [scoreCard, turnCard] = cards();

    fireEvent.click(confirmButtonOf(scoreCard)!);
    await waitFor(() => expect(confirmButtonOf(turnCard)).toBeDisabled());
    fireEvent.click(confirmButtonOf(turnCard)!);

    expect(confirmAssistantProposal).toHaveBeenCalledTimes(1);
    expect(confirmAssistantProposal).toHaveBeenCalledWith('live-1', 'p1', undefined);
    expect(within(turnCard).getByText("Un'altra conferma è in corso.")).toBeInTheDocument();

    await act(async () => first.resolve(proposal({ id: 'p1', status: 'Accepted' })));

    await waitFor(() => expect(confirmButtonOf(cards()[1])).toBeEnabled());
    expect(cards()[0]).toHaveAttribute('data-status', 'Accepted');
  });

  it('the first status of a turn expires the cards still Pending from earlier turns', async () => {
    getAssistant.mockResolvedValue(panel());
    const release = deferred<void>();
    askSessionAssistant.mockImplementation(heldTurn([{ type: 'status' }], release.promise));

    renderPanel();
    await waitFor(() => expect(cards()).toHaveLength(1));

    await act(async () => ask('a chi tocca?'));

    await waitFor(() => expect(cards()[0]).toHaveAttribute('data-status', 'Expired'));
    expect(within(cards()[0]).getByText('Scaduta')).toBeInTheDocument();
    expect(confirmButtonOf(cards()[0])).toBeNull();
    expect(screen.getByRole('textbox', { name: "Domanda all'assistente" })).toBeDisabled();

    getAssistant.mockResolvedValue(panel({ proposals: [proposal({ status: 'Expired' })] }));
    await act(async () => release.resolve());
  });

  it('a turn streams its card under the answer that produced it', async () => {
    getAssistant.mockResolvedValue(panel({ messages: [], proposals: [] }));
    const release = deferred<void>();
    askSessionAssistant.mockImplementation(
      heldTurn(
        [
          { type: 'status' },
          { type: 'status', tool: 'proponi_punteggio' },
          { type: 'proposal', proposal: proposal({ id: 'p9', messageId: 'm9' }) },
          { type: 'answer', text: 'Confermala dalla card.' },
        ],
        release.promise
      )
    );

    renderPanel();
    await screen.findByText(/io propongo, tu confermi/);
    await act(async () => ask('Marco fa 5 punti'));

    const answer = (await screen.findByText('Confermala dalla card.')).closest('li')!;
    expect(within(answer).getByRole('article')).toHaveAttribute('data-status', 'Pending');
    expect(screen.getByText('Preparo un punteggio…')).toBeInTheDocument();

    await act(async () => release.resolve());
  });

  it('a Stale or Failed card says why and cannot be confirmed', async () => {
    getAssistant.mockResolvedValue(
      panel({
        proposals: [
          proposal({ id: 'p1', status: 'Stale' }),
          proposal({ id: 'p2', status: 'Failed', failureCode: 'proposal_not_applicable' }),
        ],
      })
    );

    renderPanel();
    await waitFor(() => expect(cards()).toHaveLength(2));
    const [stale, failed] = cards();

    expect(within(stale).getByText('Superata: la partita è cambiata')).toBeInTheDocument();
    expect(within(failed).getByText('Non applicata')).toBeInTheDocument();
    expect(
      within(failed).getByText('La proposta non vale più per questa partita.')
    ).toBeInTheDocument();
    expect(confirmButtonOf(stale)).toBeNull();
    expect(confirmButtonOf(failed)).toBeNull();
  });

  it('a confirmation refused with proposal_stale says so, and the card is read again', async () => {
    getAssistant.mockResolvedValueOnce(panel());
    getAssistant.mockResolvedValue(panel({ proposals: [proposal({ status: 'Stale' })] }));
    confirmAssistantProposal.mockRejectedValue(
      new ApiError({ message: 'stale', statusCode: 409, code: 'proposal_stale' })
    );

    renderPanel();
    await waitFor(() => expect(cards()).toHaveLength(1));
    fireEvent.click(confirmButtonOf(cards()[0])!);

    expect(
      await screen.findByText('La partita è cambiata dalla proposta: non è stato scritto nulla.')
    ).toBeInTheDocument();
    await waitFor(() => expect(cards()[0]).toHaveAttribute('data-status', 'Stale'));
  });

  it('a correction confirms the corrected points', async () => {
    getAssistant.mockResolvedValue(panel());
    confirmAssistantProposal.mockResolvedValue(proposal({ status: 'Edited', confirmedPoints: 6 }));

    renderPanel();
    await waitFor(() => expect(cards()).toHaveLength(1));
    fireEvent.click(within(cards()[0]).getByRole('button', { name: 'Correggi' }));
    fireEvent.change(within(cards()[0]).getByLabelText('Punti corretti'), {
      target: { value: '6' },
    });
    fireEvent.click(within(cards()[0]).getByRole('button', { name: 'Conferma con correzione' }));

    await waitFor(() => expect(confirmAssistantProposal).toHaveBeenCalledWith('live-1', 'p1', 6));
  });

  it('with the assistant off, says why and disables the input', async () => {
    getAssistant.mockResolvedValue(
      panel({
        availability: { enabled: false, code: 'assistant_disabled' },
        messages: [],
        proposals: [],
      })
    );

    renderPanel();

    expect(await screen.findByText("L'assistente non è attivo.")).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: "Domanda all'assistente" })).toBeDisabled();
  });

  it('a turn refused before it starts says why and drops the unsaved question', async () => {
    getAssistant.mockResolvedValue(panel({ messages: [], proposals: [] }));
    askSessionAssistant.mockImplementation(
      async function* refused(): AsyncGenerator<AssistantTurnEvent> {
        throw new ApiError({ message: 'over', statusCode: 409, code: 'session_state_invalid' });
      }
    );

    renderPanel();
    await screen.findByText(/io propongo, tu confermi/);
    await act(async () => ask('a chi tocca?'));

    expect(
      await screen.findByText("La partita è conclusa: l'assistente non risponde più.")
    ).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText('a chi tocca?')).not.toBeInTheDocument());
  });
});

describe('SessionAssistantPanel — «Annulla» on the last card written (#4728)', () => {
  const undoOf = (card: HTMLElement) =>
    card.querySelector<HTMLButtonElement>('[data-slot="assistant-proposal-undo"]');

  it('only the last card written offers «Annulla», and undoing it puts the cell back', async () => {
    const first = proposal({ id: 'p1', cellValueBefore: 0, cellWasEmpty: true });
    const second = proposal({
      id: 'p3',
      round: 2,
      cellValueBefore: 4,
      cellWasEmpty: false,
      resultingValue: 9,
    });
    getAssistant.mockResolvedValue(panel({ proposals: [first, second] }));
    confirmAssistantProposal
      .mockResolvedValueOnce({ ...first, status: 'Accepted' })
      .mockResolvedValueOnce({ ...second, status: 'Accepted' });
    undoScore.mockResolvedValueOnce(undefined);

    renderPanel();
    await waitFor(() => expect(cards()).toHaveLength(2));
    expect(cards().map(undoOf)).toEqual([null, null]);

    fireEvent.click(confirmButtonOf(cards()[0])!);
    await waitFor(() => expect(undoOf(cards()[0])).not.toBeNull());
    expect(undoOf(cards()[1])).toBeNull();

    // The second card written takes the place of the first.
    fireEvent.click(confirmButtonOf(cards()[1])!);
    await waitFor(() => expect(undoOf(cards()[1])).not.toBeNull());
    expect(undoOf(cards()[0])).toBeNull();

    fireEvent.click(undoOf(cards()[1])!);

    await waitFor(() =>
      expect(within(cards()[1]).getByText('Annullato: tornato a 4')).toBeInTheDocument()
    );
    expect(undoScore).toHaveBeenCalledWith('live-1', {
      playerId: 'marco',
      round: 2,
      dimension: 'punti',
      writtenValue: 9,
      previousValue: 4,
    });
    expect(cards().map(undoOf)).toEqual([null, null]);
    // The answer belongs to the card it was asked from.
    expect(within(cards()[0]).queryByText(/Annullato/)).toBeNull();
  });
});

describe('SessionAssistantPanel — the limits of a turn (#5420)', () => {
  const RESETS_AT = '2026-12-21T00:00:00Z';

  it('with the plan quota over, says how many were used and when the count restarts, and disables the input', async () => {
    getAssistant.mockResolvedValue(
      panel({
        availability: {
          enabled: false,
          code: 'tier_limit_exceeded',
          quota: { used: 30, max: 30, resetsAt: RESETS_AT },
        },
        messages: [],
        proposals: [],
      })
    );

    renderPanel();

    const notice = await screen.findByRole('status', {
      name: (_, element) => element.getAttribute('data-slot') === 'session-assistant-unavailable',
    });
    expect(notice).toHaveTextContent('ne hai usate 30 su 30');
    // L'ora nel fuso di chi legge, come nella chat: non «mezzanotte UTC».
    expect(notice).toHaveTextContent(`riparte alle ${localTimeOf(new Date(RESETS_AT))}`);
    expect(screen.getByRole('textbox', { name: "Domanda all'assistente" })).toBeDisabled();
  });

  it('a turn refused past the quota says so, and the panel read again says until when', async () => {
    getAssistant.mockResolvedValueOnce(panel({ messages: [], proposals: [] }));
    getAssistant.mockResolvedValue(
      panel({
        availability: {
          enabled: false,
          code: 'tier_limit_exceeded',
          quota: { used: 30, max: 30, resetsAt: RESETS_AT },
        },
        messages: [],
        proposals: [],
      })
    );
    askSessionAssistant.mockImplementation(
      async function* refused(): AsyncGenerator<AssistantTurnEvent> {
        throw new ApiError({ message: 'over', statusCode: 403, code: 'tier_limit_exceeded' });
      }
    );

    renderPanel();
    await screen.findByText(/io propongo, tu confermi/);
    await act(async () => ask('a chi tocca?'));

    expect(
      await screen.findByText('Per oggi le domande del tuo piano sono finite.')
    ).toBeInTheDocument();
    expect(await screen.findByText(/ne hai usate 30 su 30/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: "Domanda all'assistente" })).toBeDisabled();
  });

  it('a turn refused because another one is still open says to wait for it', async () => {
    getAssistant.mockResolvedValue(panel({ messages: [], proposals: [] }));
    askSessionAssistant.mockImplementation(
      async function* refused(): AsyncGenerator<AssistantTurnEvent> {
        // Ciò che createApiError fa del 429 del limitatore: il codice è il testo di body.error.
        throw new RateLimitError({ message: 'Rate limit exceeded.', code: 'Too Many Requests' });
      }
    );

    renderPanel();
    await screen.findByText(/io propongo, tu confermi/);
    await act(async () => ask('a chi tocca?'));

    expect(
      await screen.findByText("C'è già una domanda in corso: aspetta la risposta e riprova.")
    ).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: "Domanda all'assistente" })).toBeEnabled();
  });
});

describe('SessionAssistantPanel — sources (#4411)', () => {
  const citation = {
    documentId: 'pdf-1',
    pageNumber: 3,
    relevanceScore: 0.9,
    snippetPreview: null,
    copyrightTier: 'protected' as const,
    paraphrasedSnippet: 'Quattro tessere per espositore.',
    isPublic: false,
  };

  it('after a reload, shows the sources under the answer that cited them, and none elsewhere', async () => {
    getAssistant.mockResolvedValue(
      panel({
        messages: [
          { id: 'm1', role: 'user', content: 'quante tessere?', createdAt: '2026-10-15T10:00:00Z' },
          {
            id: 'm2',
            role: 'assistant',
            content: 'Quattro per espositore (pagina 3).',
            createdAt: '2026-10-15T10:00:01Z',
            citations: [citation],
          },
          { id: 'm3', role: 'user', content: 'a chi tocca?', createdAt: '2026-10-15T10:01:00Z' },
          {
            id: 'm4',
            role: 'assistant',
            content: 'Tocca a Giulia.',
            createdAt: '2026-10-15T10:01:01Z',
          },
        ],
        proposals: [],
      })
    );

    const { container } = renderPanel();

    expect(await screen.findByText('Quattro per espositore (pagina 3).')).toBeInTheDocument();
    const sources = container.querySelectorAll('[data-slot="session-assistant-sources"]');
    expect(sources).toHaveLength(1);
    expect(
      within(sources[0] as HTMLElement).getByText('1 fonte dal regolamento')
    ).toBeInTheDocument();
    expect(
      screen
        .getByText('Quattro per espositore (pagina 3).')
        .closest('li')
        ?.querySelector('[data-slot="session-assistant-sources"]')
    ).not.toBeNull();
  });

  it('shows the sources of an answer as the turn delivers it', async () => {
    getAssistant.mockResolvedValue(panel({ messages: [], proposals: [] }));
    const release = deferred<void>();
    askSessionAssistant.mockImplementation(
      heldTurn(
        [
          { type: 'status' },
          { type: 'status', tool: 'cerca_regole' },
          { type: 'answer', text: 'Quattro per espositore.', citations: [citation] },
        ],
        release.promise
      )
    );

    const { container } = renderPanel();
    await screen.findByText(/io propongo, tu confermi/);
    await act(async () => ask('quante tessere?'));

    const answer = (await screen.findByText('Quattro per espositore.')).closest('li')!;
    expect(answer.querySelectorAll('[data-slot="session-assistant-sources"]')).toHaveLength(1);
    expect(container.querySelectorAll('[data-slot="session-assistant-sources"]')).toHaveLength(1);

    await act(async () => release.resolve());
  });
});

describe('SessionAssistantPanel — game without a rulebook (#4729)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  const rulesNotice = () => document.querySelector('[data-slot="session-assistant-rules-missing"]');

  it('says the assistant cannot answer rules questions when the game has no rulebook ready', async () => {
    getAssistant.mockResolvedValue(panel({ rulesLoaded: false }));
    renderPanel();

    await waitFor(() => expect(rulesNotice()).not.toBeNull());
    expect(rulesNotice()).toHaveAttribute('role', 'status');
    expect(rulesNotice()).toHaveTextContent(/non c'è ancora un regolamento pronto/i);
    expect(rulesNotice()).toHaveTextContent(/non posso rispondere sulle regole/i);
    expect(rulesNotice()).toHaveTextContent(/indicizzazione/i);
  });

  // #4729: «Carica il PDF dalla scheda del gioco» pointed at a page without a way there. The notice now leads to the
  // upload of the game's PDFs, the place the page of the game sends to (`GamePageLinks.upload`).
  it('leads to the upload of the PDF of the game', async () => {
    getAssistant.mockResolvedValue(panel({ rulesLoaded: false }));
    renderPanel({ gameId: 'game-1' });

    await waitFor(() => expect(rulesNotice()).not.toBeNull());
    const link = within(rulesNotice() as HTMLElement).getByRole('link', {
      name: 'Carica il PDF delle regole',
    });
    expect(link).toHaveAttribute('href', '/library/game-1/kb');
    expect(rulesNotice()).not.toHaveTextContent(/scheda del gioco/i);
  });

  // #4729: the link leaves the live page, and the host comes back after the upload. With the app's defaults
  // (`refetchOnMount: false`, five minutes of `staleTime`) the panel would keep the notice it had, for a PDF that may
  // now be ready. A plain `new QueryClient()` refetches on mount and cannot see this: these two use `makeQueryClient`.
  describe('coming back to the game, with the defaults of the app', () => {
    it('while the notice is up, the panel reads the rules again', async () => {
      const client = makeQueryClient();
      getAssistant.mockResolvedValue(panel({ rulesLoaded: false }));
      const first = renderPanel({ gameId: 'game-1' }, client);
      await waitFor(() => expect(rulesNotice()).not.toBeNull());
      first.unmount();

      getAssistant.mockResolvedValue(panel({ rulesLoaded: true }));
      renderPanel({ gameId: 'game-1' }, client);

      await waitFor(() => expect(getAssistant).toHaveBeenCalledTimes(2));
      await waitFor(() => expect(rulesNotice()).toBeNull());
    });

    it('with the rules ready, it keeps what it has: no second read', async () => {
      const client = makeQueryClient();
      getAssistant.mockResolvedValue(panel({ rulesLoaded: true }));
      const first = renderPanel({ gameId: 'game-1' }, client);
      await screen.findByText('Ecco la proposta.');
      first.unmount();

      renderPanel({ gameId: 'game-1' }, client);

      await screen.findByText('Ecco la proposta.');
      expect(getAssistant).toHaveBeenCalledTimes(1);
    });
  });

  it('without the id of the game it still says what is missing, with no link to nowhere', async () => {
    getAssistant.mockResolvedValue(panel({ rulesLoaded: false }));
    renderPanel({ gameId: null });

    await waitFor(() => expect(rulesNotice()).not.toBeNull());
    expect(rulesNotice()).toHaveTextContent(/non posso rispondere sulle regole/i);
    expect(within(rulesNotice() as HTMLElement).queryByRole('link')).toBeNull();
    expect(rulesNotice()).not.toHaveTextContent(/scheda del gioco/i);
  });

  it('says nothing when the game has a rulebook', async () => {
    getAssistant.mockResolvedValue(panel({ rulesLoaded: true }));
    renderPanel();

    await screen.findByText('Ecco la proposta.');
    expect(rulesNotice()).toBeNull();
  });

  it.each([null, undefined])(
    'says nothing when the server cannot tell (rulesLoaded %s): no game, or a private game',
    async rulesLoaded => {
      getAssistant.mockResolvedValue(panel({ rulesLoaded }));
      renderPanel();

      await screen.findByText('Ecco la proposta.');
      expect(rulesNotice()).toBeNull();
    }
  );

  it('does not add a second note when the assistant is off: the reason is already on screen', async () => {
    getAssistant.mockResolvedValue(
      panel({
        availability: { enabled: false, code: 'assistant_disabled' },
        messages: [],
        proposals: [],
        rulesLoaded: false,
      })
    );
    renderPanel();

    await screen.findByText(/L'assistente non è attivo/);
    expect(rulesNotice()).toBeNull();
  });
});
