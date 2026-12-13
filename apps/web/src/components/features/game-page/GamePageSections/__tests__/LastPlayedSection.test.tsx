/**
 * @vitest-environment jsdom
 *
 * LastPlayedSection — «Ultima partita» della pagina del gioco (#5315): quando, quanto è durata, chi c'era e chi ha
 * vinto. L'utente è «Tu», riconosciuto dall'id e non dal nome. Mockup: page-game-and-who-plays.html, state-01-default e
 * state-04-private (vuota: «Non ci hai ancora giocato.»).
 *
 * Le date sono a mezzogiorno UTC: il giorno è lo stesso in ogni fuso da UTC−11 a UTC+11, quindi il test non dipende dal
 * fuso della macchina (la CI gira in UTC, qui Europe/Rome). L'anno corrente lo dà `vi.setSystemTime`, solo per `Date`.
 */

import { render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { GamePlayCompletedSessionDto } from '@/lib/api/schemas/live-sessions.schemas';

import { LastPlayedSection } from '../LastPlayedSection';

const ME = '11111111-1111-4111-8111-111111111111';
const MARCO = '22222222-2222-4222-8222-222222222222';

function completed(
  overrides: Partial<GamePlayCompletedSessionDto> = {}
): GamePlayCompletedSessionDto {
  return {
    id: '55555555-5555-4555-8555-555555555555',
    completedAt: '2026-12-02T12:00:00Z',
    durationMinutes: 55,
    players: [
      { userId: ME, displayName: 'Aaron', isWinner: false },
      { userId: MARCO, displayName: 'Marco', isWinner: false },
      { userId: null, displayName: 'Giulia', isWinner: true },
    ],
    ...overrides,
  };
}

function section(): HTMLElement {
  return screen.getByRole('region', { name: 'Ultima partita' });
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2026-12-12T12:00:00Z'));
});

afterEach(() => {
  vi.useRealTimers();
});

describe('LastPlayedSection', () => {
  it('dice il giorno e la durata', () => {
    render(
      <LastPlayedSection
        lastCompleted={{ status: 'ready', data: completed() }}
        currentUserId={ME}
      />
    );
    expect(within(section()).getByText('Mercoledì 2 dicembre · 55 min')).toBeInTheDocument();
  });

  it('i giocatori in ordine di posto, l’utente come «Tu», e chi ha vinto', () => {
    render(
      <LastPlayedSection
        lastCompleted={{ status: 'ready', data: completed() }}
        currentUserId={ME}
      />
    );
    expect(within(section()).getByText('Tu, Marco, Giulia · ha vinto Giulia')).toBeInTheDocument();
  });

  it('«Tu» si riconosce dall’id: un ospite con il nome dell’utente resta col suo nome', () => {
    const players = [
      { userId: ME, displayName: 'Aaron', isWinner: false },
      { userId: null, displayName: 'Aaron', isWinner: false },
    ];
    render(
      <LastPlayedSection
        lastCompleted={{ status: 'ready', data: completed({ players }) }}
        currentUserId={ME}
      />
    );
    expect(within(section()).getByText('Tu, Aaron')).toBeInTheDocument();
  });

  it('se ha vinto l’utente: «hai vinto tu»', () => {
    const players = [
      { userId: ME, displayName: 'Aaron', isWinner: true },
      { userId: MARCO, displayName: 'Marco', isWinner: false },
    ];
    render(
      <LastPlayedSection
        lastCompleted={{ status: 'ready', data: completed({ players }) }}
        currentUserId={ME}
      />
    );
    expect(within(section()).getByText('Tu, Marco · hai vinto tu')).toBeInTheDocument();
  });

  it('senza utente noto nessuno è «Tu»', () => {
    render(
      <LastPlayedSection
        lastCompleted={{ status: 'ready', data: completed() }}
        currentUserId={null}
      />
    );
    expect(
      within(section()).getByText('Aaron, Marco, Giulia · ha vinto Giulia')
    ).toBeInTheDocument();
  });

  it('una partita di un altro anno porta l’anno; senza ora d’inizio, nessuna durata', () => {
    render(
      <LastPlayedSection
        lastCompleted={{
          status: 'ready',
          data: completed({ completedAt: '2025-11-28T12:00:00Z', durationMinutes: null }),
        }}
        currentUserId={ME}
      />
    );
    expect(within(section()).getByText('Venerdì 28 novembre 2025')).toBeInTheDocument();
  });

  it('una partita chiusa sotto il minuto non dice «0 min»: resta solo il giorno', () => {
    // The server rounds the duration to the minute (`GetGamePlaySummaryQueryHandler.DurationMinutes`): a game closed
    // after a few seconds arrives as 0.
    render(
      <LastPlayedSection
        lastCompleted={{ status: 'ready', data: completed({ durationMinutes: 0 }) }}
        currentUserId={ME}
      />
    );
    expect(within(section()).getByText('Mercoledì 2 dicembre')).toBeInTheDocument();
    expect(within(section()).queryByText(/min/)).not.toBeInTheDocument();
  });

  it('una durata che non è un tempo (negativa) non si scrive', () => {
    render(
      <LastPlayedSection
        lastCompleted={{ status: 'ready', data: completed({ durationMinutes: -3 }) }}
        currentUserId={ME}
      />
    );
    expect(within(section()).getByText('Mercoledì 2 dicembre')).toBeInTheDocument();
  });

  it('esattamente un minuto si scrive: «· 1 min»', () => {
    render(
      <LastPlayedSection
        lastCompleted={{ status: 'ready', data: completed({ durationMinutes: 1 }) }}
        currentUserId={ME}
      />
    );
    expect(within(section()).getByText('Mercoledì 2 dicembre · 1 min')).toBeInTheDocument();
  });

  it('senza durata (nessuna ora d’inizio) resta solo il giorno, anche nell’anno in corso', () => {
    render(
      <LastPlayedSection
        lastCompleted={{ status: 'ready', data: completed({ durationMinutes: null }) }}
        currentUserId={ME}
      />
    );
    expect(within(section()).getByText('Mercoledì 2 dicembre')).toBeInTheDocument();
  });

  it('vuota: «Non ci hai ancora giocato.»', () => {
    render(
      <LastPlayedSection lastCompleted={{ status: 'ready', data: null }} currentUserId={ME} />
    );
    expect(within(section()).getByText('Non ci hai ancora giocato.')).toBeInTheDocument();
  });

  it('mentre legge non dice che non ci hai giocato', () => {
    render(<LastPlayedSection lastCompleted={{ status: 'loading' }} currentUserId={ME} />);
    expect(section()).toHaveAttribute('aria-busy', 'true');
    expect(within(section()).queryByText('Non ci hai ancora giocato.')).not.toBeInTheDocument();
  });

  it('se la lettura fallisce lo dice', () => {
    render(<LastPlayedSection lastCompleted={{ status: 'error' }} currentUserId={ME} />);
    expect(
      within(section()).getByText('Non è stato possibile leggere le tue partite.')
    ).toBeInTheDocument();
  });
});
