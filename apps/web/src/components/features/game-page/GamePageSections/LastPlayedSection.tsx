/**
 * #5315 (tappa 2 di #5297): «Ultima partita» della pagina del gioco (mockup `page-game-and-who-plays.html`,
 * state-01-default e state-04-private). Dall'ultima partita live completata dell'utente su questo gioco
 * (`GamePlaySummaryDto.lastCompleted`, decisione 5 del piano): il giorno e la durata (da un minuto in su), i giocatori
 * in ordine di posto, chi ha vinto. L'utente è «Tu», riconosciuto dal suo id: due giocatori possono avere lo stesso nome.
 *
 * Il giorno si scrive nel fuso del browser, con l'anno solo se non è quello corrente.
 */

import type { JSX } from 'react';

import { format, isSameYear } from 'date-fns';
import { it } from 'date-fns/locale';

import type { GamePlayCompletedSessionDto } from '@/lib/api/schemas/live-sessions.schemas';

import {
  GamePageSection,
  SectionCard,
  SectionError,
  SectionLoading,
  type SectionData,
} from './GamePageSection';

export interface LastPlayedSectionProps {
  /** L'ultima partita completata; `data` null: l'utente non ci ha ancora giocato. */
  readonly lastCompleted: SectionData<GamePlayCompletedSessionDto | null>;
  /** L'id dell'utente che guarda, per dire «Tu»; assente finché non si sa chi è. */
  readonly currentUserId: string | null | undefined;
}

/**
 * La durata più breve che la sezione scrive. Il server la arrotonda al minuto (`GetGamePlaySummaryQueryHandler`,
 * `Math.Round`, che a metà va al pari): una partita chiusa dopo pochi secondi arriva come 0, e «0 min» non dice niente.
 * Da poco più di 30 secondi l'arrotondamento dà già 1 (30 secondi esatti danno 0): la pagina non vede i secondi.
 */
const SHORTEST_DURATION_MINUTES = 1;

/** «Mercoledì 2 dicembre · 55 min», o «Venerdì 28 novembre 2025» per un altro anno e senza durata. */
function whenLabel(game: GamePlayCompletedSessionDto): string {
  const date = new Date(game.completedAt);
  const day = format(date, isSameYear(date, new Date()) ? 'EEEE d MMMM' : 'EEEE d MMMM yyyy', {
    locale: it,
  });
  const capitalized = day.charAt(0).toUpperCase() + day.slice(1);
  return game.durationMinutes != null && game.durationMinutes >= SHORTEST_DURATION_MINUTES
    ? `${capitalized} · ${game.durationMinutes} min`
    : capitalized;
}

/** «Tu, Marco, Giulia · ha vinto Giulia». */
function playersLabel(
  game: GamePlayCompletedSessionDto,
  currentUserId: string | null | undefined
): string {
  const isMe = (userId: string | null) => !!currentUserId && userId === currentUserId;
  const names = game.players.map(player => (isMe(player.userId) ? 'Tu' : player.displayName));
  const winner = game.players.find(player => player.isWinner);
  if (!winner) return names.join(', ');
  const won = isMe(winner.userId) ? 'hai vinto tu' : `ha vinto ${winner.displayName}`;
  return `${names.join(', ')} · ${won}`;
}

export function LastPlayedSection({
  lastCompleted,
  currentUserId,
}: LastPlayedSectionProps): JSX.Element {
  return (
    <GamePageSection title="Ultima partita" busy={lastCompleted.status === 'loading'}>
      {lastCompleted.status === 'loading' ? (
        <SectionLoading />
      ) : lastCompleted.status === 'error' ? (
        <SectionError>Non è stato possibile leggere le tue partite.</SectionError>
      ) : lastCompleted.data === null ? (
        <SectionCard>
          <p className="text-muted-foreground">Non ci hai ancora giocato.</p>
        </SectionCard>
      ) : (
        <SectionCard>
          <p className="font-bold">{whenLabel(lastCompleted.data)}</p>
          {lastCompleted.data.players.length > 0 ? (
            <p className="text-muted-foreground">
              {playersLabel(lastCompleted.data, currentUserId)}
            </p>
          ) : null}
        </SectionCard>
      )}
    </GamePageSection>
  );
}
