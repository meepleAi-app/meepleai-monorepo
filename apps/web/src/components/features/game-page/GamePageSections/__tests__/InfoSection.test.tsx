/**
 * @vitest-environment jsdom
 *
 * InfoSection — «Informazioni» della pagina del gioco (#5315): la descrizione, i dati del gioco, «Vedi nel catalogo ›»
 * e la modifica della copertina personale (`CustomCoverDialog`, quella di oggi), che vale solo per un gioco del
 * catalogo nella libreria. Mockup: page-game-and-who-plays.html, state-01-default.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { makeQueryClient } from '@/lib/queryClient';

import { InfoSection, type InfoSectionProps } from '../InfoSection';

const GAME_ID = '22222222-2222-4222-8222-222222222222';

const CATALOG: InfoSectionProps['game'] = {
  id: GAME_ID,
  description: 'Gli uccelli arrivano nella tua riserva naturale.',
  specs: [
    { label: 'Giocatori', value: '1–5' },
    { label: 'Età', value: '10+' },
  ],
  links: { catalog: `/games/${GAME_ID}?vista=catalogo` },
  cover: { custom: false },
};

function renderSection(game: InfoSectionProps['game'] = CATALOG) {
  render(
    <QueryClientProvider client={makeQueryClient()}>
      <InfoSection game={game} />
    </QueryClientProvider>
  );
}

function section(): HTMLElement {
  return screen.getByRole('region', { name: 'Informazioni' });
}

describe('InfoSection', () => {
  it('mostra la descrizione e i dati del gioco', () => {
    renderSection();
    expect(
      within(section()).getByText('Gli uccelli arrivano nella tua riserva naturale.')
    ).toBeInTheDocument();
    const terms = within(section())
      .getAllByRole('term')
      .map(term => term.textContent);
    const values = within(section())
      .getAllByRole('definition')
      .map(value => value.textContent);
    expect(terms).toEqual(['Giocatori', 'Età']);
    expect(values).toEqual(['1–5', '10+']);
  });

  // The label is `muted-foreground`: on the dark `bg-muted` it was 4.43:1 (#999 on #333), under AA, until #5396; it
  // is 5.01:1 now. On `bg-background` it is 6.90:1 dark and 6.4:1 light (globals.css).
  it('le etichette dei dati stanno su una superficie dove il testo attenuato supera AA', () => {
    renderSection();
    for (const term of within(section()).getAllByRole('term')) {
      expect(term).toHaveClass('text-muted-foreground');
      expect(term.parentElement).toHaveClass('bg-background');
      expect(term.parentElement).not.toHaveClass('bg-muted');
    }
  });

  it('«Vedi nel catalogo ›» porta alla pagina del catalogo', () => {
    renderSection();
    expect(within(section()).getByRole('link', { name: 'Vedi nel catalogo' })).toHaveAttribute(
      'href',
      `/games/${GAME_ID}?vista=catalogo`
    );
  });

  it('«Cambia copertina» apre la modifica della copertina personale', async () => {
    renderSection();
    fireEvent.click(within(section()).getByRole('button', { name: 'Cambia copertina' }));
    const dialog = await screen.findByRole('dialog', { name: 'Personalizza copertina' });
    // No personal cover yet: nothing to remove.
    expect(
      within(dialog).queryByRole('button', { name: 'Rimuovi copertina personalizzata' })
    ).not.toBeInTheDocument();
  });

  it('con una copertina personale si può anche toglierla', async () => {
    renderSection({ ...CATALOG, cover: { custom: true } });
    fireEvent.click(within(section()).getByRole('button', { name: 'Cambia copertina' }));
    const dialog = await screen.findByRole('dialog', { name: 'Personalizza copertina' });
    expect(
      within(dialog).getByRole('button', { name: 'Rimuovi copertina personalizzata' })
    ).toBeInTheDocument();
  });

  it('un gioco privato: niente catalogo né copertina da cambiare', () => {
    renderSection({ ...CATALOG, links: { catalog: null }, cover: null });
    expect(within(section()).queryByRole('link')).not.toBeInTheDocument();
    expect(within(section()).queryByRole('button')).not.toBeInTheDocument();
  });

  it('senza descrizione né dati lo dice', () => {
    renderSection({
      ...CATALOG,
      description: null,
      specs: [],
      links: { catalog: null },
      cover: null,
    });
    expect(
      within(section()).getByText('Nessuna informazione su questo gioco.')
    ).toBeInTheDocument();
  });

  it('senza descrizione ma con i dati mostra i dati, e non dice che manca tutto', () => {
    renderSection({ ...CATALOG, description: null });
    expect(within(section()).getAllByRole('term')).toHaveLength(2);
    expect(
      within(section()).queryByText('Nessuna informazione su questo gioco.')
    ).not.toBeInTheDocument();
  });

  // The model decodes the entities of the description (`&lt;img src=x&gt;` becomes `<img src=x>`): what comes out is
  // text, and must stay text. Read as markup it would be an element of the page, with its handlers.
  it('una descrizione con un tag lo mostra come testo, senza farne un elemento', () => {
    const { container } = render(
      <QueryClientProvider client={makeQueryClient()}>
        <InfoSection
          game={{
            ...CATALOG,
            description: '<img src=x onerror="alert(1)"> <b>grassetto</b> &lt;i&gt;',
          }}
        />
      </QueryClientProvider>
    );
    expect(
      within(section()).getByText('<img src=x onerror="alert(1)"> <b>grassetto</b> &lt;i&gt;')
    ).toBeVisible();
    expect(container.querySelector('img, b, i')).toBeNull();
  });
});
