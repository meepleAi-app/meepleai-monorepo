/**
 * ExtraMeepleCardDrawer — il drawer dell'agente non porta più la chat (#5367, D-8).
 *
 * La chat sta in `/library/[gameId]/agent`. `agent` non ha più un contenuto proprio nel
 * drawer: cade nel ramo «non supportato» di `DrawerEntityRouter`, come ogni tipo che il
 * router non conosce. Il `chat` resta il dettaglio di un thread, senza la chat viva.
 */

import { render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { DRAWER_TEST_IDS } from '../drawer-test-ids';
import { ExtraMeepleCardDrawer } from '../ExtraMeepleCardDrawer';

describe('ExtraMeepleCardDrawer — agent e chat (#5367)', () => {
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

  it('chat: il drawer mostra il dettaglio del thread', () => {
    render(<ExtraMeepleCardDrawer entityType="chat" entityId="thread-1" open onClose={vi.fn()} />);

    expect(screen.getByTestId(DRAWER_TEST_IDS.LOADING_SKELETON)).toBeInTheDocument();
    expect(screen.queryByTestId(DRAWER_TEST_IDS.ERROR_STATE)).not.toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith('/api/v1/chat/threads/thread-1', expect.anything());
  });
});
