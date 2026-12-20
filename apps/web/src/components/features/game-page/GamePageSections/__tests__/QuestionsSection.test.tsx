/**
 * @vitest-environment jsdom
 *
 * QuestionsSection — «Le tue domande» della pagina del gioco (#5315, #5367): le ultime domande fatte sul gioco, ciascuna
 * con il link al suo thread nella chat del gioco (`?thread=`), e «Nuova conversazione ›» per aprirne una pulita
 * (`?new=1`). La chat sta a `/library/[id]/agent` per un gioco del catalogo e a `/library/private/[id]/agent` per uno
 * privato. Mockup: page-game-and-who-plays.html, state-01-default; page-game-chat.html, state-02.
 *
 * Gli istanti sono a mezzogiorno UTC e «ora» lo fissa `vi.setSystemTime` (solo `Date`): «oggi», «ieri» e la data breve
 * sono gli stessi in ogni fuso da UTC−11 a UTC+11.
 */

import { render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { GameQuestion } from '@/hooks/queries/useGameQuestions';
import type { ChatGameRef } from '@/lib/chat/game-chat-href';

import { QuestionsSection } from '../QuestionsSection';

const GAME: ChatGameRef = { kind: 'catalog', id: 'game-1' };
const PRIVATE_GAME: ChatGameRef = { kind: 'private', id: 'p-1' };

const QUESTIONS: GameQuestion[] = [
  {
    threadId: 'thread-1',
    question: 'Quante carte uccello si pescano a fine round?',
    askedAt: '2026-12-11T12:00:00Z',
  },
  {
    threadId: 'thread-1',
    question: 'Il potere marrone si attiva quando gioco l’uccello?',
    askedAt: '2026-11-02T12:00:00Z',
  },
];

function section(): HTMLElement {
  return screen.getByRole('region', { name: 'Le tue domande' });
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2026-12-12T12:00:00Z'));
});

afterEach(() => {
  vi.useRealTimers();
});

describe('QuestionsSection', () => {
  it('un tocco su una domanda apre il suo thread, anche due dello stesso thread', () => {
    render(
      <QuestionsSection
        questions={{ status: 'ready', data: QUESTIONS }}
        game={GAME}
        canStartNew={false}
      />
    );
    const links = within(section()).getAllByRole('link');
    expect(links.map(link => link.getAttribute('href'))).toEqual([
      '/library/game-1/agent?thread=thread-1',
      '/library/game-1/agent?thread=thread-1',
    ]);
    expect(links[0]).toHaveAccessibleName(/Quante carte uccello si pescano a fine round\?/);
  });

  it('ogni domanda apre il thread suo, non quello della prima', () => {
    render(
      <QuestionsSection
        questions={{
          status: 'ready',
          data: [
            { threadId: 'thread-1', question: 'Una?', askedAt: '2026-12-11T12:00:00Z' },
            { threadId: 'thread-2', question: 'Due?', askedAt: '2026-12-10T12:00:00Z' },
          ],
        }}
        game={GAME}
        canStartNew={false}
      />
    );
    expect(
      within(section())
        .getAllByRole('link')
        .map(link => link.getAttribute('href'))
    ).toEqual(['/library/game-1/agent?thread=thread-1', '/library/game-1/agent?thread=thread-2']);
  });

  it('gioco privato: il thread sulla rotta privata', () => {
    render(
      <QuestionsSection
        questions={{ status: 'ready', data: QUESTIONS }}
        game={PRIVATE_GAME}
        canStartNew={false}
      />
    );
    expect(
      within(section())
        .getAllByRole('link')
        .map(link => link.getAttribute('href'))
    ).toEqual([
      '/library/private/p-1/agent?thread=thread-1',
      '/library/private/p-1/agent?thread=thread-1',
    ]);
  });

  it('dice quando è stata fatta: «ieri», poi la data breve', () => {
    render(
      <QuestionsSection
        questions={{ status: 'ready', data: QUESTIONS }}
        game={GAME}
        canStartNew={false}
      />
    );
    const [first, second] = within(section()).getAllByRole('link');
    expect(within(first).getByText('ieri')).toBeInTheDocument();
    expect(within(second).getByText('2 nov')).toBeInTheDocument();
  });

  // The mockup: «ieri», «4 dic», «28 nov». Not «8 giorni fa» in the days between yesterday and a month ago.
  it('fra ieri e un mese fa la data breve, come nel mockup; oggi «oggi»', () => {
    render(
      <QuestionsSection
        questions={{
          status: 'ready',
          data: [
            { threadId: 'thread-1', question: 'Oggi?', askedAt: '2026-12-12T12:00:00Z' },
            { threadId: 'thread-2', question: 'Due giorni fa?', askedAt: '2026-12-10T12:00:00Z' },
            { threadId: 'thread-3', question: 'Otto giorni fa?', askedAt: '2026-12-04T12:00:00Z' },
            { threadId: 'thread-4', question: 'Il mese scorso?', askedAt: '2026-11-28T12:00:00Z' },
          ],
        }}
        game={GAME}
        canStartNew={false}
      />
    );
    // The question, when it was asked, the chevron.
    expect(
      within(section())
        .getAllByRole('link')
        .map(link => link.textContent)
    ).toEqual([
      'Oggi?oggi›',
      'Due giorni fa?10 dic›',
      'Otto giorni fa?4 dic›',
      'Il mese scorso?28 nov›',
    ]);
  });

  // The date is `muted-foreground`: on the dark `bg-muted` it was 4.43:1, under AA, until #5396 (5.01:1 now).
  // Hovered, the row turns to the page background, where it is 6.90:1 dark and 6.4:1 light.
  it('passandoci sopra la data resta leggibile (AA) anche nel tema scuro', () => {
    render(
      <QuestionsSection
        questions={{ status: 'ready', data: QUESTIONS }}
        game={GAME}
        canStartNew={false}
      />
    );
    for (const link of within(section()).getAllByRole('link')) {
      expect(link).toHaveClass('hover:bg-background');
      expect(link).not.toHaveClass('hover:bg-muted');
    }
  });

  it('una domanda di un altro anno dice anche l’anno', () => {
    render(
      <QuestionsSection
        questions={{
          status: 'ready',
          data: [
            { threadId: 'thread-1', question: 'Lo scorso anno?', askedAt: '2025-12-04T12:00:00Z' },
          ],
        }}
        game={GAME}
        canStartNew={false}
      />
    );
    expect(within(section()).getByText('4 dic 2025')).toBeInTheDocument();
  });

  it('«Nuova conversazione» apre una conversazione pulita, anche quando non ce n’è ancora nessuna', () => {
    render(<QuestionsSection questions={{ status: 'ready', data: [] }} game={GAME} canStartNew />);
    expect(within(section()).getByRole('link', { name: 'Nuova conversazione' })).toHaveAttribute(
      'href',
      '/library/game-1/agent?new=1'
    );
  });

  it('«Nuova conversazione» di un gioco privato apre la sua chat', () => {
    render(
      <QuestionsSection questions={{ status: 'ready', data: [] }} game={PRIVATE_GAME} canStartNew />
    );
    expect(within(section()).getByRole('link', { name: 'Nuova conversazione' })).toHaveAttribute(
      'href',
      '/library/private/p-1/agent?new=1'
    );
  });

  // The link used to say «Nuova ›» with «conversazione» for screen readers only: now the words are on the page.
  it('«Nuova conversazione» si legge per intero', () => {
    render(<QuestionsSection questions={{ status: 'ready', data: [] }} game={GAME} canStartNew />);
    const link = within(section()).getByRole('link', { name: 'Nuova conversazione' });
    expect(link).toHaveTextContent(/^Nuova conversazione ›$/);
    expect(link.querySelector('.sr-only')).toBeNull();
  });

  it('canStartNew falso: «Nuova conversazione» non c’è', () => {
    render(
      <QuestionsSection
        questions={{ status: 'ready', data: QUESTIONS }}
        game={GAME}
        canStartNew={false}
      />
    );
    expect(within(section()).queryByRole('link', { name: /Nuova/ })).not.toBeInTheDocument();
  });

  it('vuota lo dice', () => {
    render(
      <QuestionsSection questions={{ status: 'ready', data: [] }} game={GAME} canStartNew={false} />
    );
    expect(
      within(section()).getByText('Non hai ancora fatto domande su questo gioco.')
    ).toBeInTheDocument();
    expect(within(section()).queryByRole('link')).not.toBeInTheDocument();
  });

  it('mentre legge non dice che è vuota', () => {
    render(<QuestionsSection questions={{ status: 'loading' }} game={GAME} canStartNew={false} />);
    expect(section()).toHaveAttribute('aria-busy', 'true');
    expect(
      within(section()).queryByText('Non hai ancora fatto domande su questo gioco.')
    ).not.toBeInTheDocument();
  });

  it('se la lettura fallisce lo dice', () => {
    render(<QuestionsSection questions={{ status: 'error' }} game={GAME} canStartNew={false} />);
    expect(
      within(section()).getByText('Non è stato possibile leggere le tue domande.')
    ).toBeInTheDocument();
  });
});
