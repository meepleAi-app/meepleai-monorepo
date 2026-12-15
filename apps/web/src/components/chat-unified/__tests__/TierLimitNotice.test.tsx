/**
 * #4168 (5g-b), #5286, #5367 (C6) — l'avviso della domanda fermata dalla quota del piano.
 *
 * Come il client legge e dice la quota sta in `lib/__tests__/tier-limit.test.ts`. Qui l'avviso
 * che se ne ricava: cosa è successo e quando riparte, senza rimandi ai piani.
 */

import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { localTimeOf, TIER_LIMIT_TITLE } from '@/lib/tier-limit';

import { TierLimitNotice, TierLimitRegion } from '../TierLimitNotice';

describe('TierLimitNotice', () => {
  const limit = {
    current: 20,
    max: 20,
    upgradeUrl: '/pricing',
    resetsAt: '2026-12-15T00:00:00Z',
  };

  it('dice cosa è successo e quando riparte, senza rimandi ai piani (#5286)', () => {
    render(<TierLimitNotice limit={limit} />);

    expect(screen.getByText(TIER_LIMIT_TITLE)).toBeInTheDocument();
    expect(screen.getByTestId('tier-limit-exceeded')).toHaveTextContent(
      `Hai usato 20 domande su 20 del tuo piano. Il conteggio riparte alle ${localTimeOf(new Date(limit.resetsAt))}.`
    );
    expect(screen.queryByRole('link')).toBeNull();
    expect(screen.queryByText(/piani|Premium|acquista/i)).toBeNull();
    // L'indirizzo dei piani non è da nessuna parte nel DOM: nessun link nascosto, nessun testo.
    expect(screen.getByTestId('tier-limit-exceeded').innerHTML).not.toContain('/pricing');
  });

  it('dice solo che sono finite, quando il backend non manda i numeri', () => {
    render(<TierLimitNotice limit={{ upgradeUrl: '/pricing', resetsAt: limit.resetsAt }} />);

    expect(screen.getByTestId('tier-limit-exceeded')).toHaveTextContent(
      'Hai usato tutte le domande di oggi del tuo piano.'
    );
    expect(screen.queryByRole('link')).toBeNull();
  });

  /** Non è un guasto: un riquadro neutro, senza il rosso dell'errore. */
  it('è un riquadro neutro, senza il rosso di un errore', () => {
    render(<TierLimitNotice limit={limit} />);

    const notice = screen.getByTestId('tier-limit-exceeded');
    expect(notice).toHaveClass('bg-muted', 'border-border-strong');
    expect(notice.className).not.toMatch(/destructive|red-|rose-/);
  });
});

/**
 * L'avviso compare dopo l'invio, senza che il fuoco si sposti. Una regione viva montata già piena
 * non viene annunciata da tutti gli screen reader; una che c'è da prima e poi si riempie, sì. Per
 * questo le viste montano la regione sempre, vuota, e l'avviso ci entra dentro.
 */
describe('TierLimitRegion', () => {
  it('is in the page before there is anything to say', () => {
    render(<TierLimitRegion limit={null} className="mx-4" />);

    const region = screen.getByRole('status');
    expect(region).toBeEmptyDOMElement();
    // Vuota non occupa spazio: i margini arrivano con l'avviso.
    expect(region).not.toHaveClass('mx-4');
  });

  it('holds the notice once the quota stops a question', () => {
    const { rerender } = render(<TierLimitRegion limit={null} className="mx-4" />);
    const region = screen.getByRole('status');

    rerender(
      <TierLimitRegion limit={{ current: 3, max: 3, upgradeUrl: '/pricing' }} className="mx-4" />
    );

    // Lo stesso nodo di prima, ora pieno: è questo che fa partire l'annuncio.
    expect(screen.getByRole('status')).toBe(region);
    expect(region).toContainElement(screen.getByTestId('tier-limit-exceeded'));
    expect(region).toHaveClass('mx-4');
  });
});
