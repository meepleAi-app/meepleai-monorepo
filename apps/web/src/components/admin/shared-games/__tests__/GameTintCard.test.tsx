/** #5305 (tappa 1 di #5297): la card «Tinta» della pagina admin di un gioco del catalogo. */
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

const setTint = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { sharedGames: { setTint } } }));

import { GameTintCard } from '../GameTintCard';

function renderCard(props: Partial<Parameters<typeof GameTintCard>[0]> = {}) {
  const onSaved = vi.fn();
  render(
    <GameTintCard
      gameId="game-1"
      tint="Bosco"
      tintIsOverridden={false}
      onSaved={onSaved}
      {...props}
    />
  );
  return { onSaved };
}

describe('GameTintCard (#5305)', () => {
  beforeEach(() => {
    setTint.mockReset();
    setTint.mockResolvedValue(undefined);
  });

  it('con la tinta automatica, «Automatica» è scelta e dice quale tinta ha dato la copertina', () => {
    renderCard();
    expect(screen.getByRole('radio', { name: /automatica/i })).toBeChecked();
    expect(screen.getByText(/ora Bosco, dalla copertina/i)).toBeInTheDocument();
  });

  it('con una tinta scelta a mano, quella è scelta', () => {
    renderCard({ tint: 'Notte', tintIsOverridden: true });
    expect(screen.getByRole('radio', { name: 'Notte' })).toBeChecked();
    expect(screen.getByRole('radio', { name: /automatica/i })).not.toBeChecked();
  });

  it('il campione di «Automatica» mostra la tinta calcolata', () => {
    renderCard({ tint: 'Petrolio', tintIsOverridden: false });
    expect(screen.getByTestId('game-tint-automatic-swatch')).toHaveAttribute(
      'data-tint',
      'Petrolio'
    );
  });

  it('con una tinta scelta a mano, il campione di «Automatica» non finge un colore', () => {
    // Il dettaglio porta solo la tinta effettiva: quella calcolata non si conosce, e la tinta della
    // casa al suo posto direbbe il falso.
    renderCard({ tint: 'Notte', tintIsOverridden: true });
    expect(screen.getByTestId('game-tint-automatic-swatch')).not.toHaveAttribute('data-tint');
  });

  it('offre le otto tinte più «Automatica»', () => {
    renderCard();
    expect(screen.getAllByRole('radio')).toHaveLength(9);
  });

  it('scegliere una tinta la salva subito e lo dice', async () => {
    const { onSaved } = renderCard();
    fireEvent.click(screen.getByRole('radio', { name: 'Viola' }));

    await waitFor(() => expect(setTint).toHaveBeenCalledWith('game-1', 'Viola'));
    expect(await screen.findByText(/tinta salvata: viola/i)).toBeInTheDocument();
    expect(onSaved).toHaveBeenCalledOnce();
  });

  it('«Automatica» manda null', async () => {
    renderCard({ tint: 'Notte', tintIsOverridden: true });
    fireEvent.click(screen.getByRole('radio', { name: /automatica/i }));

    await waitFor(() => expect(setTint).toHaveBeenCalledWith('game-1', null));
  });

  it('se il salvataggio fallisce lo dice e torna alla scelta di prima', async () => {
    setTint.mockRejectedValueOnce(new Error('boom'));
    const { onSaved } = renderCard({ tint: 'Notte', tintIsOverridden: true });
    fireEvent.click(screen.getByRole('radio', { name: 'Sabbia' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/non salvata/i);
    expect(screen.getByRole('radio', { name: 'Notte' })).toBeChecked();
    expect(onSaved).not.toHaveBeenCalled();
  });

  it('mentre salva, le scelte sono disabilitate; dopo tornano attive', async () => {
    let finish: () => void = () => undefined;
    setTint.mockImplementationOnce(() => new Promise<void>(resolve => (finish = resolve)));
    renderCard();
    fireEvent.click(screen.getByRole('radio', { name: 'Viola' }));

    await waitFor(() => expect(screen.getByRole('radio', { name: 'Bosco' })).toBeDisabled());
    expect(screen.getByRole('radio', { name: /automatica/i })).toBeDisabled();

    finish();
    await waitFor(() => expect(screen.getByRole('radio', { name: 'Bosco' })).toBeEnabled());
  });

  it('segue la tinta nuova quando la pagina rilegge il gioco', () => {
    // Un altro admin l'ha cambiata: il refetch porta props nuovi alla card già montata.
    const props = { gameId: 'game-1', onSaved: vi.fn() };
    const { rerender } = render(<GameTintCard {...props} tint="Bosco" tintIsOverridden={false} />);
    expect(screen.getByRole('radio', { name: /automatica/i })).toBeChecked();

    rerender(<GameTintCard {...props} tint="Notte" tintIsOverridden />);
    expect(screen.getByRole('radio', { name: 'Notte' })).toBeChecked();

    rerender(<GameTintCard {...props} tint="Petrolio" tintIsOverridden={false} />);
    expect(screen.getByRole('radio', { name: /automatica/i })).toBeChecked();
    expect(screen.getByText(/ora Petrolio, dalla copertina/i)).toBeInTheDocument();
  });

  it('mentre salva, una rilettura della pagina non le toglie la scelta appena fatta', async () => {
    let finish: () => void = () => undefined;
    setTint.mockImplementationOnce(() => new Promise<void>(resolve => (finish = resolve)));
    const props = { gameId: 'game-1', onSaved: vi.fn() };
    const { rerender } = render(<GameTintCard {...props} tint="Bosco" tintIsOverridden={false} />);
    fireEvent.click(screen.getByRole('radio', { name: 'Viola' }));
    await waitFor(() => expect(screen.getByRole('radio', { name: 'Bosco' })).toBeDisabled());

    rerender(<GameTintCard {...props} tint="Notte" tintIsOverridden />);
    expect(screen.getByRole('radio', { name: 'Viola' })).toBeChecked();

    finish();
    expect(await screen.findByText(/tinta salvata: viola/i)).toBeInTheDocument();
  });

  it('il gruppo delle tinte ha un nome', () => {
    renderCard();
    expect(screen.getByRole('radiogroup', { name: 'Tinta' })).toBeInTheDocument();
  });
});
