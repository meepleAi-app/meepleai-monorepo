/**
 * @vitest-environment jsdom
 *
 * HouseRulesSection — «Regole della casa» della pagina di un gioco del catalogo (#5315), portate da `/games/[id]`: le
 * stesse azioni (`useHouseRulesEditor`, quello di `GameDetailHouseRulesList`) sulla stessa memoria del gioco
 * (`useGameMemory`), disegnate come le altre sezioni della pagina. Mockup: page-game-and-who-plays.html,
 * state-01-default, sul telefono chiaro e scuro e sul desktop («Aggiungi ›» accanto al titolo, una scheda con una
 * regola per riga).
 *
 * Un gioco senza memoria risponde 404 (`GET /agent-memory/games/{id}/memory`): per la pagina non è un guasto, è un
 * elenco vuoto, come su `/games/[id]`.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import type { GameMemoryDto } from '@/lib/api/clients/agentMemoryClient';
import { ApiError, NotFoundError, ServerError, ValidationError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';

import { toast } from '@/components/layout/Toast';

import { HouseRulesSection } from '../HouseRulesSection';

vi.mock('@/components/layout/Toast', () => ({
  toast: { error: vi.fn(), success: vi.fn() },
}));

vi.mock('@/lib/api', () => ({
  api: {
    agentMemory: {
      getGameMemory: vi.fn(),
      addHouseRule: vi.fn(),
      updateHouseRule: vi.fn(),
      removeHouseRule: vi.fn(),
    },
  },
}));

const GAME_ID = '22222222-2222-4222-8222-222222222222';

const MEMORY: GameMemoryDto = {
  id: 'memory-1',
  gameId: GAME_ID,
  ownerId: '11111111-1111-4111-8111-111111111111',
  houseRules: [
    {
      id: '99999999-9999-4999-8999-999999999999',
      description: 'Il cibo avanzato a fine partita vale 1 punto ogni 3.',
      addedAt: '2026-12-01T10:00:00Z',
      source: 'UserAdded',
    },
  ],
  notes: [],
};

async function memoryApi() {
  const { api } = await import('@/lib/api');
  return api.agentMemory as unknown as Record<
    'getGameMemory' | 'addHouseRule' | 'updateHouseRule' | 'removeHouseRule',
    Mock
  >;
}

function renderSection() {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
  render(
    <QueryClientProvider client={queryClient}>
      <HouseRulesSection gameId={GAME_ID} />
    </QueryClientProvider>
  );
}

/**
 * La sezione «Regole della casa»: una regione con quel nome in ogni stato (in lettura, fallita, arrivata), con il titolo
 * di secondo livello come le altre sezioni della pagina.
 */
function section(): HTMLElement {
  const region = screen.getByRole('region', { name: 'Regole della casa' });
  expect(
    within(region).getByRole('heading', { level: 2, name: 'Regole della casa' })
  ).toBeVisible();
  return region;
}

const RULE = MEMORY.houseRules[0];

const SECOND = {
  ...RULE,
  id: '88888888-8888-4888-8888-888888888888',
  description: 'Il primo giocatore pesca una carta in meno.',
};

const REFUSED = () =>
  new ServerError({ message: 'Internal server error', endpoint: `/games/${GAME_ID}/memory` });
/** The cap of #5386: a 400 with the code `house_rules_limit`, and a message in English. */
const OVER_THE_CAP = () =>
  new ApiError({
    message: 'A game\u2019s memory cannot hold more than 20 house rules.',
    statusCode: 400,
    code: 'house_rules_limit',
    endpoint: `/games/${GAME_ID}/memory/house-rules`,
  });
const LIMIT_MESSAGE =
  'Le regole della casa di questo gioco sono al limite: al massimo 20 regole, e 6000 caratteri in tutto. Accorcia o elimina una regola.';

/** Elimina della regola che dice `description`, confermato nel dialogo; la memoria si rilegge con `after`. */
async function deleteRule(description: string): Promise<void> {
  const row = within(within(section()).getByRole('list'))
    .getAllByRole('listitem')
    .find(item => within(item).queryByText(description));
  const trash = within(row!).getByRole('button', { name: 'Elimina' });
  trash.focus();
  fireEvent.click(trash);
  const confirm = await screen.findByRole('dialog', { name: 'Eliminare la regola?' });
  fireEvent.click(within(confirm).getByRole('button', { name: 'Elimina' }));
  await waitFor(() =>
    expect(screen.queryByRole('dialog', { name: 'Eliminare la regola?' })).not.toBeInTheDocument()
  );
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('HouseRulesSection', () => {
  it('elenca le regole della casa del gioco, sotto un titolo di sezione come le altre', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    renderSection();
    // The section that is reading is replaced by the list once the memory arrives: wait on the page, then look inside.
    await screen.findByText('Il cibo avanzato a fine partita vale 1 punto ogni 3.');
    expect(
      within(section()).getByText('Il cibo avanzato a fine partita vale 1 punto ogni 3.')
    ).toBeInTheDocument();
    expect(memory.getGameMemory).toHaveBeenCalledWith(GAME_ID);
    expect(screen.queryByRole('heading', { level: 3 })).not.toBeInTheDocument();
  });

  it('una regola nuova va alla memoria del gioco', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.addHouseRule.mockResolvedValue(undefined);
    renderSection();
    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    fireEvent.change(within(section()).getByPlaceholderText('Scrivi una regola della casa...'), {
      target: { value: 'Si pesca una carta in più al primo turno.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Aggiungi' }));
    await waitFor(() =>
      expect(memory.addHouseRule).toHaveBeenCalledWith(
        GAME_ID,
        'Si pesca una carta in più al primo turno.'
      )
    );
  });

  it('una regola modificata va alla memoria del gioco, che poi si rilegge', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.updateHouseRule.mockResolvedValue(undefined);
    renderSection();
    await screen.findByText(RULE.description);

    fireEvent.click(within(section()).getByRole('button', { name: 'Modifica' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Testo della regola' }), {
      target: { value: 'Il cibo avanzato vale 1 punto ogni 2.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Salva' }));

    await waitFor(() =>
      expect(memory.updateHouseRule).toHaveBeenCalledWith(
        GAME_ID,
        RULE.id,
        'Il cibo avanzato vale 1 punto ogni 2.'
      )
    );
    await waitFor(() => expect(memory.getGameMemory).toHaveBeenCalledTimes(2));
  });

  it('una regola eliminata, dopo la conferma, se ne va dalla memoria del gioco, che poi si rilegge', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.removeHouseRule.mockResolvedValue(undefined);
    renderSection();
    await screen.findByText(RULE.description);

    fireEvent.click(within(section()).getByRole('button', { name: 'Elimina' }));
    const confirm = await screen.findByRole('dialog', { name: 'Eliminare la regola?' });
    expect(memory.removeHouseRule).not.toHaveBeenCalled();
    fireEvent.click(within(confirm).getByRole('button', { name: 'Elimina' }));

    await waitFor(() => expect(memory.removeHouseRule).toHaveBeenCalledWith(GAME_ID, RULE.id));
    await waitFor(() => expect(memory.getGameMemory).toHaveBeenCalledTimes(2));
  });

  it('un gioco senza memoria (404) ha l’elenco vuoto, non un errore', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockRejectedValue(
      new NotFoundError({ message: 'HTTP 404', endpoint: `/games/${GAME_ID}/memory` })
    );
    renderSection();
    await screen.findByText(
      'Nessuna regola della casa. Aggiungine una per personalizzare le regole del gioco.'
    );
    expect(
      within(section()).getByText(
        'Nessuna regola della casa. Aggiungine una per personalizzare le regole del gioco.'
      )
    ).toBeInTheDocument();
    expect(
      within(section()).queryByText('Non è stato possibile leggere le regole della casa.')
    ).not.toBeInTheDocument();
  });

  it('la prima regola di un gioco senza memoria: mentre la memoria si rilegge la sezione resta, col fuoco su «Aggiungi regola»', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockRejectedValueOnce(
      new NotFoundError({ message: 'HTTP 404', endpoint: `/games/${GAME_ID}/memory` })
    );
    let answerRefetch: (value: GameMemoryDto) => void = () => {};
    memory.getGameMemory.mockImplementationOnce(
      () =>
        new Promise<GameMemoryDto>(resolve => {
          answerRefetch = resolve;
        })
    );
    memory.addHouseRule.mockResolvedValue(undefined);
    renderSection();

    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' }), {
      target: { value: RULE.description },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Aggiungi' }));

    // The rule created the memory: the page reads it again, and the section does not go back to «reading».
    await waitFor(() => expect(memory.getGameMemory).toHaveBeenCalledTimes(2));
    expect(section()).not.toHaveAttribute('aria-busy');
    expect(within(section()).getByRole('button', { name: 'Aggiungi regola' })).toHaveFocus();

    answerRefetch(MEMORY);
    expect(await within(section()).findByText(RULE.description)).toBeInTheDocument();
    expect(within(section()).getByRole('button', { name: 'Aggiungi regola' })).toHaveFocus();
  });

  it('mentre legge non dice che è vuota', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockReturnValue(new Promise(() => {}));
    renderSection();
    expect(section()).toHaveAttribute('aria-busy', 'true');
    expect(within(section()).queryByText(/Nessuna regola della casa/)).not.toBeInTheDocument();
  });

  it('è una sezione come le altre della pagina: niente scheda arrotondata sua né testo in monospace', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockRejectedValue(
      new NotFoundError({ message: 'HTTP 404', endpoint: `/games/${GAME_ID}/memory` })
    );
    renderSection();
    const empty = await screen.findByText(
      'Nessuna regola della casa. Aggiungine una per personalizzare le regole del gioco.'
    );
    // The empty text is the muted sentence of a section card, as «Non hai ancora fatto domande su questo gioco.».
    expect(empty).toHaveClass('text-muted-foreground');
    expect(empty).not.toHaveClass('font-mono');
    expect(section()).not.toHaveClass('rounded-2xl');
    expect(section().querySelector('.font-mono')).toBeNull();
  });

  it('«Aggiungi ›» sta accanto al titolo come «Nuova ›» e «Gestisci ›», col nome «Aggiungi regola»', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    renderSection();
    const add = await screen.findByRole('button', { name: 'Aggiungi regola' });
    expect(add).toHaveTextContent(/^Aggiungi\s*regola\s*›$/);
    expect(within(add).getByText('›')).toHaveAttribute('aria-hidden', 'true');
  });

  it('la casella della regola nuova ha un nome, non solo il segnaposto', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    renderSection();
    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    expect(
      within(section()).getByRole('textbox', { name: 'Nuova regola della casa' })
    ).toHaveAttribute('placeholder', 'Scrivi una regola della casa...');
  });

  it('Annulla e Aggiungi tolgono il modulo e riportano il fuoco su «Aggiungi regola»', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.addHouseRule.mockResolvedValue(undefined);
    renderSection();

    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    fireEvent.click(within(section()).getByRole('button', { name: 'Annulla' }));
    expect(within(section()).queryByRole('textbox')).not.toBeInTheDocument();
    expect(within(section()).getByRole('button', { name: 'Aggiungi regola' })).toHaveFocus();

    fireEvent.click(within(section()).getByRole('button', { name: 'Aggiungi regola' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' }), {
      target: { value: 'Si pesca una carta in più al primo turno.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Aggiungi' }));
    expect(within(section()).queryByRole('textbox')).not.toBeInTheDocument();
    expect(within(section()).getByRole('button', { name: 'Aggiungi regola' })).toHaveFocus();
  });

  it('Annulla svuota la casella: riaperta, la regola nuova riparte vuota', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    renderSection();
    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' }), {
      target: { value: 'Una regola lasciata a metà' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Annulla' }));
    fireEvent.click(within(section()).getByRole('button', { name: 'Aggiungi regola' }));
    expect(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' })).toHaveValue(
      ''
    );
  });

  it('una regola vuota o di soli spazi non si aggiunge', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    renderSection();
    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    const add = within(section()).getByRole('button', { name: 'Aggiungi' });
    expect(add).toBeDisabled();
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' }), {
      target: { value: '   ' },
    });
    expect(add).toBeDisabled();
    fireEvent.click(add);
    expect(memory.addHouseRule).not.toHaveBeenCalled();
  });

  it('con il modulo aperto e nessuna regola non resta un elenco vuoto', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockRejectedValue(
      new NotFoundError({ message: 'HTTP 404', endpoint: `/games/${GAME_ID}/memory` })
    );
    renderSection();
    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    expect(within(section()).queryByRole('list')).not.toBeInTheDocument();
    expect(within(section()).queryByText(/Nessuna regola della casa/)).not.toBeInTheDocument();
  });

  it('una regola per riga; Modifica ed Elimina dicono di quale regola sono', async () => {
    const memory = await memoryApi();
    const second = {
      ...RULE,
      id: '88888888-8888-4888-8888-888888888888',
      description: 'Il primo giocatore pesca una carta in meno.',
    };
    memory.getGameMemory.mockResolvedValue({ ...MEMORY, houseRules: [RULE, second] });
    renderSection();
    await screen.findByText(second.description);

    const rows = within(within(section()).getByRole('list')).getAllByRole('listitem');
    expect(rows).toHaveLength(2);
    expect(within(rows[1]).getByRole('button', { name: 'Modifica' })).toHaveAccessibleDescription(
      second.description
    );
    expect(within(rows[1]).getByRole('button', { name: 'Elimina' })).toHaveAccessibleDescription(
      second.description
    );
    expect(within(rows[0]).getByRole('button', { name: 'Modifica' })).toHaveAccessibleDescription(
      RULE.description
    );
  });

  it('Modifica apre solo la sua regola: le altre restano testo', async () => {
    const memory = await memoryApi();
    const second = {
      ...RULE,
      id: '88888888-8888-4888-8888-888888888888',
      description: 'Il primo giocatore pesca una carta in meno.',
    };
    memory.getGameMemory.mockResolvedValue({ ...MEMORY, houseRules: [RULE, second] });
    renderSection();
    await screen.findByText(second.description);

    const rows = within(within(section()).getByRole('list')).getAllByRole('listitem');
    fireEvent.click(within(rows[1]).getByRole('button', { name: 'Modifica' }));

    expect(within(section()).getAllByRole('textbox')).toHaveLength(1);
    expect(within(rows[1]).getByRole('textbox', { name: 'Testo della regola' })).toHaveValue(
      second.description
    );
    expect(within(rows[0]).getByText(RULE.description)).toBeInTheDocument();
    expect(within(rows[0]).getByRole('button', { name: 'Modifica' })).toBeInTheDocument();
  });

  it('Annulla e Salva della modifica riportano il fuoco sulla Modifica di quella regola', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.updateHouseRule.mockResolvedValue(undefined);
    renderSection();
    await screen.findByText(RULE.description);

    fireEvent.click(within(section()).getByRole('button', { name: 'Modifica' }));
    expect(within(section()).getByRole('textbox', { name: 'Testo della regola' })).toHaveValue(
      RULE.description
    );
    fireEvent.click(within(section()).getByRole('button', { name: 'Annulla' }));
    expect(within(section()).getByRole('button', { name: 'Modifica' })).toHaveFocus();

    fireEvent.click(within(section()).getByRole('button', { name: 'Modifica' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Testo della regola' }), {
      target: { value: '  ' },
    });
    expect(within(section()).getByRole('button', { name: 'Salva' })).toBeDisabled();
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Testo della regola' }), {
      target: { value: 'Il cibo avanzato vale 1 punto ogni 2.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Salva' }));
    expect(within(section()).getByRole('button', { name: 'Modifica' })).toHaveFocus();
  });

  it('la conferma annullata non elimina la regola', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    renderSection();
    await screen.findByText(RULE.description);

    fireEvent.click(within(section()).getByRole('button', { name: 'Elimina' }));
    const confirm = await screen.findByRole('dialog', { name: 'Eliminare la regola?' });
    fireEvent.click(within(confirm).getByRole('button', { name: 'Annulla' }));
    await waitFor(() =>
      expect(screen.queryByRole('dialog', { name: 'Eliminare la regola?' })).not.toBeInTheDocument()
    );
    expect(memory.removeHouseRule).not.toHaveBeenCalled();
  });

  it('un guasto lo dice', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockRejectedValue(
      new ServerError({ message: 'Internal server error', endpoint: `/games/${GAME_ID}/memory` })
    );
    renderSection();
    await screen.findByText('Non è stato possibile leggere le regole della casa.');
    expect(section()).not.toHaveAttribute('aria-busy');
  });

  // The trash of the deleted rule had the focus, given back by the dialog, and goes with its row: the focus fell on
  // <body>. It goes to the Modifica of the rule next to it, or to «Aggiungi ›» when no rule is left.
  it('dopo l’eliminazione il fuoco va sulla Modifica della regola che segue', async () => {
    const memory = await memoryApi();
    memory.getGameMemory
      .mockResolvedValueOnce({ ...MEMORY, houseRules: [RULE, SECOND] })
      .mockResolvedValue({ ...MEMORY, houseRules: [SECOND] });
    memory.removeHouseRule.mockResolvedValue(undefined);
    renderSection();
    await screen.findByText(SECOND.description);

    await deleteRule(RULE.description);

    await waitFor(() => expect(screen.queryByText(RULE.description)).not.toBeInTheDocument());
    const edit = within(section()).getByRole('button', { name: 'Modifica' });
    expect(edit).toHaveAccessibleDescription(SECOND.description);
    expect(edit).toHaveFocus();
  });

  it('eliminata l’ultima regola dell’elenco, il fuoco va sulla Modifica di quella prima', async () => {
    const memory = await memoryApi();
    memory.getGameMemory
      .mockResolvedValueOnce({ ...MEMORY, houseRules: [RULE, SECOND] })
      .mockResolvedValue({ ...MEMORY, houseRules: [RULE] });
    memory.removeHouseRule.mockResolvedValue(undefined);
    renderSection();
    await screen.findByText(SECOND.description);

    await deleteRule(SECOND.description);

    await waitFor(() => expect(screen.queryByText(SECOND.description)).not.toBeInTheDocument());
    const edit = within(section()).getByRole('button', { name: 'Modifica' });
    expect(edit).toHaveAccessibleDescription(RULE.description);
    expect(edit).toHaveFocus();
  });

  it('eliminata l’unica regola, il fuoco va su «Aggiungi regola»', async () => {
    const memory = await memoryApi();
    memory.getGameMemory
      .mockResolvedValueOnce(MEMORY)
      .mockResolvedValue({ ...MEMORY, houseRules: [] });
    memory.removeHouseRule.mockResolvedValue(undefined);
    renderSection();
    await screen.findByText(RULE.description);

    await deleteRule(RULE.description);

    await screen.findByText(/Nessuna regola della casa/);
    await waitFor(() =>
      expect(within(section()).getByRole('button', { name: 'Aggiungi regola' })).toHaveFocus()
    );
  });

  it('la conferma annullata riporta il fuoco sull’Elimina di quella regola', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue({ ...MEMORY, houseRules: [RULE, SECOND] });
    renderSection();
    await screen.findByText(SECOND.description);

    const trash = within(within(section()).getByRole('list')).getAllByRole('button', {
      name: 'Elimina',
    })[0];
    trash.focus();
    fireEvent.click(trash);
    const confirm = await screen.findByRole('dialog', { name: 'Eliminare la regola?' });
    fireEvent.click(within(confirm).getByRole('button', { name: 'Annulla' }));

    await waitFor(() => expect(trash).toHaveFocus());
  });

  // A write the server refused said nothing: the form closed at once and its text was lost.
  it('una regola nuova che il server rifiuta lo dice, e torna nel modulo col suo testo', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.addHouseRule.mockRejectedValue(REFUSED());
    renderSection();

    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' }), {
      target: { value: 'Si pesca una carta in più al primo turno.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Aggiungi' }));

    expect(
      await within(section()).findByRole('textbox', { name: 'Nuova regola della casa' })
    ).toHaveValue('Si pesca una carta in più al primo turno.');
    expect(toast.error).toHaveBeenCalledWith(
      'Non è stato possibile aggiungere la regola. Riprova.'
    );
  });

  it('una regola nuova rifiutata non prende il posto di quella che si sta già scrivendo', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    let refuse: (error: Error) => void = () => {};
    memory.addHouseRule.mockImplementationOnce(
      () =>
        new Promise((_resolve, reject) => {
          refuse = reject;
        })
    );
    renderSection();

    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' }), {
      target: { value: 'La prima regola.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Aggiungi' }));
    await waitFor(() => expect(memory.addHouseRule).toHaveBeenCalled());
    fireEvent.click(within(section()).getByRole('button', { name: 'Aggiungi regola' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' }), {
      target: { value: 'La seconda, a metà' },
    });

    refuse(REFUSED());

    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith(
        'Non è stato possibile aggiungere la regola. Riprova.'
      )
    );
    // The form would be refilled after the toast, on a later task: let it run before the check.
    await act(async () => {
      await new Promise(resolve => setTimeout(resolve, 0));
    });
    expect(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' })).toHaveValue(
      'La seconda, a metà'
    );
  });

  it('una modifica che il server rifiuta lo dice', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.updateHouseRule.mockRejectedValue(REFUSED());
    renderSection();
    await screen.findByText(RULE.description);

    fireEvent.click(within(section()).getByRole('button', { name: 'Modifica' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Testo della regola' }), {
      target: { value: 'Il cibo avanzato vale 1 punto ogni 2.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Salva' }));

    // The edit comes back after the toast: wait for the field, not for the toast.
    expect(
      await within(section()).findByRole('textbox', { name: 'Testo della regola' })
    ).toHaveValue('Il cibo avanzato vale 1 punto ogni 2.');
    expect(toast.error).toHaveBeenCalledWith('Non è stato possibile salvare la regola. Riprova.');
  });

  it('una modifica di una regola eliminata altrove lo dice, e rilegge la memoria: la riga se ne va (#5419)', async () => {
    const memory = await memoryApi();
    memory.getGameMemory
      .mockResolvedValueOnce(MEMORY)
      .mockResolvedValue({ ...MEMORY, houseRules: [] });
    memory.updateHouseRule.mockRejectedValue(
      new NotFoundError({ message: 'House rule not found', endpoint: `/games/${GAME_ID}/memory` })
    );
    renderSection();
    await screen.findByText(RULE.description);

    fireEvent.click(within(section()).getByRole('button', { name: 'Modifica' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Testo della regola' }), {
      target: { value: 'Il cibo avanzato vale 1 punto ogni 2.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Salva' }));

    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith('Questa regola non c’è più: è stata eliminata.')
    );
    await waitFor(() => expect(screen.queryByText(RULE.description)).not.toBeInTheDocument());
    expect(memory.getGameMemory).toHaveBeenCalledTimes(2);
    expect(within(section()).queryByRole('textbox')).not.toBeInTheDocument();
  });

  it('una regola nuova oltre il tetto dice il motivo, e torna nel modulo col suo testo (#5419)', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.addHouseRule.mockRejectedValue(OVER_THE_CAP());
    renderSection();

    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' }), {
      target: { value: 'Si pesca una carta in più al primo turno.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Aggiungi' }));

    expect(
      await within(section()).findByRole('textbox', { name: 'Nuova regola della casa' })
    ).toHaveValue('Si pesca una carta in più al primo turno.');
    expect(toast.error).toHaveBeenCalledWith(LIMIT_MESSAGE);
  });

  it('una modifica oltre il tetto dice il motivo, e torna in modifica col suo testo (#5419)', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.updateHouseRule.mockRejectedValue(OVER_THE_CAP());
    renderSection();
    await screen.findByText(RULE.description);

    fireEvent.click(within(section()).getByRole('button', { name: 'Modifica' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Testo della regola' }), {
      target: { value: 'Il cibo avanzato vale 1 punto ogni 2.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Salva' }));

    expect(
      await within(section()).findByRole('textbox', { name: 'Testo della regola' })
    ).toHaveValue('Il cibo avanzato vale 1 punto ogni 2.');
    expect(toast.error).toHaveBeenCalledWith(LIMIT_MESSAGE);
  });

  it('una regola che il validatore trova troppo lunga (422) dice la lunghezza massima (#5419)', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.addHouseRule.mockRejectedValue(
      new ValidationError({ message: 'Description cannot exceed 2000 characters' })
    );
    renderSection();

    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' }), {
      target: { value: 'Una regola.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Aggiungi' }));

    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith(
        'Una regola può essere lunga al massimo 2000 caratteri.'
      )
    );
  });

  it('un’eliminazione che il server rifiuta lo dice', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.removeHouseRule.mockRejectedValue(REFUSED());
    renderSection();
    await screen.findByText(RULE.description);

    await deleteRule(RULE.description);

    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith(
        'Non è stato possibile eliminare la regola. Riprova.'
      )
    );
    expect(within(section()).getByText(RULE.description)).toBeInTheDocument();
  });

  it('una scrittura riuscita non dice niente di sbagliato', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockResolvedValue(MEMORY);
    memory.addHouseRule.mockResolvedValue(undefined);
    renderSection();

    fireEvent.click(await screen.findByRole('button', { name: 'Aggiungi regola' }));
    fireEvent.change(within(section()).getByRole('textbox', { name: 'Nuova regola della casa' }), {
      target: { value: 'Si pesca una carta in più al primo turno.' },
    });
    fireEvent.click(within(section()).getByRole('button', { name: 'Aggiungi' }));

    await waitFor(() => expect(memory.getGameMemory).toHaveBeenCalledTimes(2));
    expect(toast.error).not.toHaveBeenCalled();
    expect(within(section()).queryByRole('textbox')).not.toBeInTheDocument();
  });
});
