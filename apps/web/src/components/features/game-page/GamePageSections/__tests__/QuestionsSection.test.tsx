/**
 * @vitest-environment jsdom
 *
 * QuestionsSection — «Le tue domande» della pagina del gioco (#5315): le ultime domande fatte sul gioco, ciascuna con il
 * link alla sua conversazione (`/chat/[threadId]`). Mockup: page-game-and-who-plays.html, state-01-default.
 *
 * Gli istanti sono a mezzogiorno UTC e «ora» lo fissa `vi.setSystemTime` (solo `Date`): «ieri» e la data breve sono gli
 * stessi in ogni fuso da UTC−11 a UTC+11.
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
