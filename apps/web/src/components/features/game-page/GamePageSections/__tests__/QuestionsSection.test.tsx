/**
 * @vitest-environment jsdom
 *
 * QuestionsSection — «Le tue domande» della pagina del gioco (#5315): le ultime domande fatte sul gioco, ciascuna con il
 * link alla sua conversazione (`/chat/[threadId]`), e «Nuova ›» per una conversazione nuova sul gioco. Mockup:
 * page-game-and-who-plays.html, state-01-default.
 *
 * Gli istanti sono a mezzogiorno UTC e «ora» lo fissa `vi.setSystemTime` (solo `Date`): «oggi», «ieri» e la data breve
 * sono gli stessi in ogni fuso da UTC−11 a UTC+11.
 */

import { render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { GameQuestion } from '@/hooks/queries/useGameQuestions';

import { QuestionsSection } from '../QuestionsSection';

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
  it('ogni domanda porta alla sua conversazione, anche due dello stesso thread', () => {
    render(<QuestionsSection questions={{ status: 'ready', data: QUESTIONS }} />);
    const links = within(section()).getAllByRole('link');
    expect(links.map(link => link.getAttribute('href'))).toEqual([
      '/chat/thread-1',
      '/chat/thread-1',
    ]);
    expect(links[0]).toHaveAccessibleName(/Quante carte uccello si pescano a fine round\?/);
  });

  it('dice quando è stata fatta: «ieri», poi la data breve', () => {
    render(<QuestionsSection questions={{ status: 'ready', data: QUESTIONS }} />);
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

  // The date is `muted-foreground`: on the dark `bg-muted` it is 4.43:1, under AA. Hovered, the row turns to the page
  // background, where it is 6.1:1 dark and 6.4:1 light.
  it('passandoci sopra la data resta leggibile (AA) anche nel tema scuro', () => {
    render(<QuestionsSection questions={{ status: 'ready', data: QUESTIONS }} />);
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
      />
    );
    expect(within(section()).getByText('4 dic 2025')).toBeInTheDocument();
  });

  it('«Nuova ›» apre una conversazione nuova, anche quando non ce n’è ancora nessuna', () => {
    render(
      <QuestionsSection
        questions={{ status: 'ready', data: [] }}
        newConversationHref="/chat/new?game=game-1"
      />
    );
    expect(within(section()).getByRole('link', { name: 'Nuova conversazione' })).toHaveAttribute(
      'href',
      '/chat/new?game=game-1'
    );
  });

  it('senza un posto dove aprirla «Nuova ›» non c’è', () => {
    render(<QuestionsSection questions={{ status: 'ready', data: QUESTIONS }} />);
    expect(within(section()).queryByRole('link', { name: /Nuova/ })).not.toBeInTheDocument();
  });

  it('vuota lo dice', () => {
    render(<QuestionsSection questions={{ status: 'ready', data: [] }} />);
    expect(
      within(section()).getByText('Non hai ancora fatto domande su questo gioco.')
    ).toBeInTheDocument();
    expect(within(section()).queryByRole('link')).not.toBeInTheDocument();
  });

  it('mentre legge non dice che è vuota', () => {
    render(<QuestionsSection questions={{ status: 'loading' }} />);
    expect(section()).toHaveAttribute('aria-busy', 'true');
    expect(
      within(section()).queryByText('Non hai ancora fatto domande su questo gioco.')
    ).not.toBeInTheDocument();
  });

  it('se la lettura fallisce lo dice', () => {
    render(<QuestionsSection questions={{ status: 'error' }} />);
    expect(
      within(section()).getByText('Non è stato possibile leggere le tue domande.')
    ).toBeInTheDocument();
  });
});
