/**
 * Round-based scoring of a LiveGameSession — #4156 fetta 2, ADR-089.
 *
 * The live page scores on `RoundScores`: one cell per player × round × dimension, with the
 * dimensions the wizard configured (`ScoringConfig`). The backend replaces a cell on every write
 * and recalculates each player's `totalScore`, which is the only total this module trusts.
 */

import type {
  LiveSessionDto,
  LiveSessionPlayerDto,
  LiveSessionRoundScoreDto,
} from '@/lib/api/schemas/live-sessions.schemas';

import type { LiveLogEntry } from './compose-session-live-state';

/** Who scores: the active players the turn rotates among. Spectators score nothing. */
export function scoringPlayers(session: LiveSessionDto): LiveSessionPlayerDto[] {
  return session.players.filter(player => player.isActive && player.role !== 'Spectator');
}

/**
 * The round of the game, derived from the turn index (#4156 D6; session-assistant spec §5.1).
 *
 * `CurrentTurnIndex` is 0 before the start, 1 at `Start()`, and grows at every turn of every
 * player; a round is a full lap of the table among `playerCount` scoring players. Before the start,
 * or without players, the round is 1.
 */
export function deriveRound(currentTurnIndex: number, playerCount: number): number {
  if (currentTurnIndex < 1 || playerCount < 1) return 1;
  return Math.floor((currentTurnIndex - 1) / playerCount) + 1;
}

/** The value of a cell, or `undefined` when nobody has scored it. Dimensions ignore case. */
export function cellValue(
  session: LiveSessionDto,
  playerId: string,
  round: number,
  dimension: string
): number | undefined {
  const wanted = dimension.toLowerCase();
  return session.roundScores.find(
    score =>
      score.playerId === playerId &&
      score.round === round &&
      score.dimension.toLowerCase() === wanted
  )?.value;
}

/** Scores are written only while the game is running, as the domain requires. */
export function canRecordScores(session: LiveSessionDto): boolean {
  return session.status === 'InProgress' || session.status === 'Paused';
}

export interface FinalScore {
  readonly playerName: string;
  readonly score: number;
  readonly isWinner: boolean;
}

/**
 * The final scores shown before closing the game: each scoring player with the total the backend
 * recalculated. The winner is the player alone in the lead; on a tie for the lead there is none.
 */
export function finalScores(session: LiveSessionDto): FinalScore[] {
  const players = scoringPlayers(session);
  const best = Math.max(...players.map(player => player.totalScore));
  const leaders = players.filter(player => player.totalScore === best);
  return players.map(player => ({
    playerName: player.displayName,
    score: player.totalScore,
    isWinner: leaders.length === 1 && leaders[0] === player,
  }));
}

/**
 * The cells of the score sheet as entries of «Eventi» (#4755): one per cell, named after the player it scores, at
 * the time the cell was last written. A confirmed score reached no log before: the log is the diary, the chat and
 * the tools, and nothing writes a score there. The cells are the session's, so the entries survive a reload and
 * reach every device. A corrected cell shows its new value at the time of the correction, not the values it had.
 *
 * The scores go in among the other entries by time, and those keep the order they came in.
 */
export function withRoundScoreEntries(
  actionLog: ReadonlyArray<LiveLogEntry>,
  session: Pick<LiveSessionDto, 'players' | 'roundScores'>,
  describe: (score: LiveSessionRoundScoreDto) => string
): LiveLogEntry[] {
  if (session.roundScores.length === 0) return [...actionLog];

  const names = new Map(session.players.map(player => [player.id, player.displayName]));
  const scores = session.roundScores
    .map((score): LiveLogEntry => ({
      id: `score:${score.playerId}:${score.round}:${score.dimension.toLowerCase()}`,
      type: 'score',
      authorName: names.get(score.playerId) ?? '',
      content: describe(score),
      timestamp: score.recordedAt,
    }))
    .sort((a, b) => instant(a.timestamp) - instant(b.timestamp));

  const merged: LiveLogEntry[] = [];
  let next = 0;
  for (const entry of actionLog) {
    while (next < scores.length && instant(scores[next].timestamp) < instant(entry.timestamp)) {
      merged.push(scores[next]);
      next += 1;
    }
    merged.push(entry);
  }

  return merged.concat(scores.slice(next));
}

/** Milliseconds of an ISO instant; an unreadable one counts as the earliest. */
function instant(timestamp: string): number {
  const ms = Date.parse(timestamp);
  return Number.isNaN(ms) ? 0 : ms;
}
