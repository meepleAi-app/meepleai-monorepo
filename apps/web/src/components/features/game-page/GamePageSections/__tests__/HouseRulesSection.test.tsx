/**
 * @vitest-environment jsdom
 *
 * HouseRulesSection — «Regole della casa» della pagina di un gioco del catalogo (#5315), portate da `/games/[id]`: lo
 * stesso elenco (`GameDetailHouseRulesList`) sulla stessa memoria del gioco (`useGameMemory`). Mockup:
 * page-game-and-who-plays.html, state-01-default.
 *
 * Un gioco senza memoria risponde 404 (`GET /agent-memory/games/{id}/memory`): per la pagina non è un guasto, è un
 * elenco vuoto, come su `/games/[id]`.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import type { GameMemoryDto } from '@/lib/api/clients/agentMemoryClient';
import { NotFoundError, ServerError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';

import { HouseRulesSection } from '../HouseRulesSection';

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

  it('mentre legge non dice che è vuota', async () => {
    const memory = await memoryApi();
    memory.getGameMemory.mockReturnValue(new Promise(() => {}));
    renderSection();
    expect(section()).toHaveAttribute('aria-busy', 'true');
    expect(within(section()).queryByText(/Nessuna regola della casa/)).not.toBeInTheDocument();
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
});
