/**
 * #5464 (tappa 4 di #5297): la partita in corso dell'utente, per la barra in cima a ogni pagina
 * (`GET /api/v1/live-sessions/in-progress`, `InProgressLiveSessionDto` del backend).
 *
 * Il server manda solo la partita iniziata e non finita che l'utente ha creato: `InProgress` o `Paused`, mai una
 * partita in preparazione. Se non c'è, risponde 204 e il client dà `null`. Il gioco porta titolo, tinta e copertina come
 * la libreria; `id` è null per una partita a nome libero, un gioco cancellato o un gioco privato di un altro: lì il
 * titolo è il nome che la partita porta con sé, la tinta è Terracotta e la copertina manca.
 */

import { z } from 'zod';

import { DEFAULT_GAME_TINT, GameTintSchema } from '@/lib/games/game-tint';

export const InProgressLiveSessionStatusSchema = z.enum(['InProgress', 'Paused']);

export const InProgressGameSchema = z.object({
  /** Null: nessun gioco leggibile (nome libero, gioco cancellato, privato di un altro). */
  id: z.string().uuid().nullable(),
  /** La partita era su un gioco privato: `/library/private/{id}` e non `/library/{id}`. */
  isPrivate: z.boolean(),
  title: z.string(),
  // Una tinta che il client non conosce (il server ne ha una in più) non spegne la barra: la tinta della casa.
  tint: GameTintSchema.catch(DEFAULT_GAME_TINT),
  coverUrl: z.string().nullable(),
});

export const InProgressLiveSessionSchema = z.object({
  /** L'id della `LiveGameSession`: quello di `/sessions/{id}/live`. */
  id: z.string().uuid(),
  status: InProgressLiveSessionStatusSchema,
  startedAt: z.string(),
  /** L'ora della pausa; null se si sta giocando. */
  pausedAt: z.string().nullable(),
  /** I giocatori seduti, senza chi guarda e senza chi è stato tolto dalla partita. */
  playerCount: z.number().int().nonnegative(),
  game: InProgressGameSchema,
});

export type InProgressGame = z.infer<typeof InProgressGameSchema>;
export type InProgressLiveSession = z.infer<typeof InProgressLiveSessionSchema>;
