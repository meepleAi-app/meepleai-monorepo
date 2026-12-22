/**
 * ExtraMeepleCardDrawer — il drawer dell'agente non porta più la chat (#5367, D-8).
 *
 * La chat sta in `/library/[gameId]/agent`. `agent` non ha più un contenuto proprio nel
 * drawer: cade nel ramo «non supportato» di `DrawerEntityRouter`, come ogni tipo che il
 * router non conosce.
 *
 * Ci cadono anche `chat`, `player`, `event` e `tool` (#3954): il loro contenuto si caricava da
 * rotte che il backend non ha (`/chat/threads/{id}`, `/players/{id}`, `/events/{id}`,
 * `/tools/{id}`), e nessuna pagina apre il drawer su quelle entità.
 */

import { render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { DRAWER_TEST_IDS } from '../drawer-test-ids';
import { ExtraMeepleCardDrawer } from '../ExtraMeepleCardDrawer';

describe('ExtraMeepleCardDrawer — agent (#5367) e le entità senza rotta (#3954)', () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    // Una richiesta che non risponde mai: se il drawer chiedesse qualcosa lo vedremmo
    // in `fetchMock`, e lo scheletro di caricamento resterebbe a schermo.
    fetchMock.mockReset();
    fetchMock.mockImplementation(() => new Promise<Response>(() => {}));
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('agent: nessuna chat nel drawer, «Tipo entità non supportato»', () => {
    render(<ExtraMeepleCardDrawer entityType="agent" entityId="agent-1" open onClose={vi.fn()} />);

    expect(screen.getByTestId(DRAWER_TEST_IDS.ERROR_STATE)).toHaveTextContent(
      'Tipo entità non supportato'
    );
    // Niente scheletro in attesa dell'agente, e nessuna richiesta del suo dettaglio.
    expect(screen.queryByTestId(DRAWER_TEST_IDS.LOADING_SKELETON)).not.toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("agent: l'intestazione dice «Dettaglio Agente», come le altre entità", () => {
    render(<ExtraMeepleCardDrawer entityType="agent" entityId="agent-1" open onClose={vi.fn()} />);

    expect(screen.getByTestId(DRAWER_TEST_IDS.ENTITY_LABEL)).toHaveTextContent('Dettaglio Agente');
  });

  it('agent: ha la larghezza di ogni altra entità, non quella a due colonne della chat', () => {
    render(
      <ExtraMeepleCardDrawer
        entityType="agent"
        entityId="agent-1"
        open
        onClose={vi.fn()}
        data-testid="drawer"
      />
    );

    const drawer = screen.getByTestId('drawer');
    expect(drawer).toHaveClass('sm:w-[600px]', 'sm:max-w-[600px]');
    expect(drawer).not.toHaveClass('sm:w-[800px]');
    expect(drawer).not.toHaveClass('sm:max-w-[800px]');
  });

  it.each(['chat', 'player', 'event', 'tool'] as const)(
    '%s: «Tipo entità non supportato», e nessuna richiesta',
    entityType => {
      render(
        <ExtraMeepleCardDrawer entityType={entityType} entityId="id-1" open onClose={vi.fn()} />
      );

      expect(screen.getByTestId(DRAWER_TEST_IDS.ERROR_STATE)).toHaveTextContent(
        'Tipo entità non supportato'
      );
      expect(screen.queryByTestId(DRAWER_TEST_IDS.LOADING_SKELETON)).not.toBeInTheDocument();
      expect(fetchMock).not.toHaveBeenCalled();
    }
  );

  it('game: un tipo con un contenuto suo resta nel router e chiede il suo dettaglio', () => {
    // L'altra direzione: il ramo «non supportato» non ha inghiottito i tipi che il drawer sa
    // ancora mostrare. Senza questo caso, un router che non riconosce più nulla passerebbe i
    // test sopra.
    render(<ExtraMeepleCardDrawer entityType="game" entityId="g-1" open onClose={vi.fn()} />);

    expect(screen.getByTestId(DRAWER_TEST_IDS.LOADING_SKELETON)).toBeInTheDocument();
    expect(screen.queryByTestId(DRAWER_TEST_IDS.ERROR_STATE)).not.toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith('/api/v1/library/games/g-1', expect.anything());
  });
});
