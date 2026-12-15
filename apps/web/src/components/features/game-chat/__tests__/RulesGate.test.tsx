/**
 * @vitest-environment jsdom
 *
 * RulesGate — la chat che non si apre su regole non pronte (#5367, tappa 3 di #5297, compito C18). Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html (state-06-rules-not-ready): la chat legge lo stato delle regole
 * quando si apre e, su un rifiuto, dice perché e cosa fare con le parole della pagina del gioco. Il campo della domanda
 * non c'è; la testata e il menu «⋯» restano, e li compone la pagina: qui c'è solo il corpo.
 *
 * Gli stati (`AskRulesAction` meno `chat`):
 * - `wait`: «Le regole sono in preparazione», senza promessa di notifica, che arriva solo a chi ha caricato il PDF;
 * - `upload`: «Per fare domande servono le regole», con «Carica PDF»;
 * - `declare`: «Le regole sono di chi ha il gioco», con «Ho il gioco», che apre la dichiarazione di possesso;
 * - `owners-only`: lo stesso titolo, per un gioco nella lista dei desideri, dove il possesso non si può dichiarare:
 *   solo il perché.
 * Ognuno ha «Torna al gioco».
 */

import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import type { GamePageModel } from '@/components/features/game-page/game-page-model';
import { toast } from '@/components/layout/Toast';
import { api } from '@/lib/api';
import { OwnershipResultSchema } from '@/lib/api/schemas/ownership.schemas';

import { RulesGate, rulesGateSubtitle, type RulesGateProps } from '../RulesGate';

vi.mock('@/components/layout/Toast', () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn(), loading: vi.fn() },
}));

vi.mock('@/lib/api', () => ({
  api: { library: { declareOwnership: vi.fn() } },
}));

const declareOwnership = api.library.declareOwnership as Mock;

beforeEach(() => {
  declareOwnership.mockReset();
});

type GateGame = Pick<GamePageModel, 'kind' | 'id' | 'title' | 'links'>;

/** Un gioco del catalogo nella libreria: i link che `gamePageModelFromLibrary` gli dà. */
const CATALOG_GAME: GateGame = {
  kind: 'catalog',
  id: 'g1',
  title: "Giardino d'Inverno",
  links: {
    chat: '/library/g1/agent',
    upload: '/library/g1/kb',
    documents: '/library/g1/kb',
    catalog: '/games/g1?vista=catalogo',
    toolkitSetup: null,
  },
};

/** Un gioco privato: nessun link di caricamento, perché il suo PDF si carica dalla pagina del gioco. */
const PRIVATE_GAME: GateGame = {
  kind: 'private',
  id: 'p1',
  title: 'Draghi di Cartone',
  links: {
    chat: '/library/private/p1/agent',
    upload: null,
    documents: null,
    catalog: null,
    toolkitSetup: '/library/private/p1/toolkit/configure',
  },
};

function renderGate(
  action: RulesGateProps['action'],
  { game = CATALOG_GAME, onDeclared = vi.fn() }: { game?: GateGame; onDeclared?: () => void } = {}
) {
  render(<RulesGate game={game} action={action} onDeclared={onDeclared} />);
  return { gate: screen.getByTestId('game-chat-rules-gate'), onDeclared };
}

describe('RulesGate', () => {
  it('in preparazione: «Le regole sono in preparazione», niente promessa di notifica, «Torna al gioco»', () => {
    const { gate } = renderGate('wait');

    // Lo stato si rilegge da solo e poi compare la chat: chi legge lo sente come un aggiornamento.
    expect(gate).toHaveAttribute('role', 'status');
    expect(within(gate).getByText('Le regole sono in preparazione')).toBeInTheDocument();
    expect(
      within(gate).getByText(
        'Il PDF è arrivato e lo stiamo leggendo: quando è pronto potrai fare domande sulle regole.'
      )
    ).toBeInTheDocument();
    // La notifica arriva solo a chi ha caricato il PDF: l'avviso non la promette.
    expect(gate).not.toHaveTextContent(/notific/i);
    // Niente da fare se non tornare indietro.
    expect(within(gate).getAllByRole('link')).toHaveLength(1);
    expect(within(gate).queryByRole('button')).not.toBeInTheDocument();
    expect(within(gate).getByRole('link', { name: 'Torna al gioco' })).toHaveAttribute(
      'href',
      '/library/g1'
    );
  });

  it('senza manuale: «Per fare domande servono le regole», «Carica PDF» → /library/g1/kb', () => {
    const { gate } = renderGate('upload');

    // Solo «in preparazione» è uno stato che cambia da sé.
    expect(gate).not.toHaveAttribute('role');
    expect(within(gate).getByText('Per fare domande servono le regole')).toBeInTheDocument();
    expect(
      within(gate).getByText(
        "Carica il PDF del regolamento: quando l'abbiamo letto potrai fare domande."
      )
    ).toBeInTheDocument();
    expect(within(gate).getByRole('link', { name: 'Carica PDF' })).toHaveAttribute(
      'href',
      '/library/g1/kb'
    );
    expect(within(gate).getByRole('link', { name: 'Torna al gioco' })).toHaveAttribute(
      'href',
      '/library/g1'
    );
  });

  it('senza manuale, gioco privato: «Carica PDF» porta alla pagina del gioco', () => {
    const { gate } = renderGate('upload', { game: PRIVATE_GAME });

    // `links.upload` è null: il PDF di un gioco privato si carica nella sezione dei documenti della sua pagina.
    expect(within(gate).getByRole('link', { name: 'Carica PDF' })).toHaveAttribute(
      'href',
      '/library/private/p1'
    );
    expect(within(gate).getByRole('link', { name: 'Torna al gioco' })).toHaveAttribute(
      'href',
      '/library/private/p1'
    );
  });

  describe('possesso', () => {
    it('«Le regole sono di chi ha il gioco», «Ho il gioco» apre la dichiarazione; dichiarato → onDeclared', async () => {
      declareOwnership.mockResolvedValue(
        OwnershipResultSchema.parse({
          gameState: 'Owned',
          ownershipDeclaredAt: '2026-12-15T10:00:00Z',
          hasRagAccess: true,
          kbCardCount: 1,
          isRagPublic: false,
        })
      );
      const { gate, onDeclared } = renderGate('declare');

      expect(gate).not.toHaveAttribute('role');
      expect(within(gate).getByText('Le regole sono di chi ha il gioco')).toBeInTheDocument();
      expect(
        within(gate).getByText(
          "Conferma di possedere una copia di Giardino d'Inverno per fare domande sul regolamento."
        )
      ).toBeInTheDocument();
      expect(within(gate).getByRole('link', { name: 'Torna al gioco' })).toHaveAttribute(
        'href',
        '/library/g1'
      );
      // Prima di premere, nessuna finestra.
      expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();

      fireEvent.click(within(gate).getByRole('button', { name: 'Ho il gioco' }));
      const dialog = await screen.findByRole('alertdialog', {
        name: "Possiedi Giardino d'Inverno?",
      });
      // Aprire la finestra non dichiara niente.
      expect(declareOwnership).not.toHaveBeenCalled();
      expect(onDeclared).not.toHaveBeenCalled();

      fireEvent.click(within(dialog).getByRole('checkbox'));
      fireEvent.click(within(dialog).getByRole('button', { name: 'Conferma Possesso' }));

      await waitFor(() => expect(declareOwnership).toHaveBeenCalledWith('g1'));
      await waitFor(() => expect(onDeclared).toHaveBeenCalledTimes(1));
      await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    });

    it('una dichiarazione rifiutata non è una dichiarazione: onDeclared non parte, la finestra resta', async () => {
      declareOwnership.mockRejectedValue(new Error('Impossibile dichiarare il possesso.'));
      const { gate, onDeclared } = renderGate('declare');

      fireEvent.click(within(gate).getByRole('button', { name: 'Ho il gioco' }));
      const dialog = await screen.findByRole('alertdialog');
      fireEvent.click(within(dialog).getByRole('checkbox'));
      fireEvent.click(within(dialog).getByRole('button', { name: 'Conferma Possesso' }));

      await waitFor(() => expect(declareOwnership).toHaveBeenCalledTimes(1));
      // Il rifiuto è stato gestito: solo dopo le due assenze dicono qualcosa.
      await waitFor(() =>
        expect(toast.error).toHaveBeenCalledWith('Impossibile dichiarare il possesso.')
      );
      expect(onDeclared).not.toHaveBeenCalled();
      expect(screen.getByRole('alertdialog')).toBeInTheDocument();
    });
  });

  it('lista dei desideri: solo il perché e «Torna al gioco»', () => {
    const { gate } = renderGate('owners-only');

    expect(gate).not.toHaveAttribute('role');
    expect(within(gate).getByText('Le regole sono di chi ha il gioco')).toBeInTheDocument();
    expect(
      within(gate).getByText(
        'Questo gioco è nella tua lista dei desideri: quando sarà tuo, dichiara di possederlo per fare domande sulle regole.'
      )
    ).toBeInTheDocument();
    // Il possesso non si dichiara da qui, e non c'è un PDF da caricare: nessuna azione se non tornare indietro.
    expect(within(gate).queryByRole('button')).not.toBeInTheDocument();
    expect(within(gate).getAllByRole('link')).toHaveLength(1);
    expect(within(gate).getByRole('link', { name: 'Torna al gioco' })).toHaveAttribute(
      'href',
      '/library/g1'
    );
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  });

  it('i sottotitoli della testata', () => {
    expect(rulesGateSubtitle('wait')).toBe('Regole in preparazione');
    expect(rulesGateSubtitle('upload')).toBe('Regole da caricare');
    expect(rulesGateSubtitle('declare')).toBe('Dichiara di avere il gioco');
    expect(rulesGateSubtitle('owners-only')).toBe('Solo per chi ha il gioco');
  });
});
