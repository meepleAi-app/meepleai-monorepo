/**
 * #5464 (tappa 4 di #5297): la libreria come home (`GET /api/v1/library/home`, `LibraryHomeResponse` del backend).
 *
 * Un elemento per gioco dell'utente, del catalogo e privato: `gameId` è l'id del catalogo oppure, con `isPrivate`, quello
 * del gioco privato (le due pagine sono `/library/{id}` e `/library/private/{id}`). `rulesReady` ha lo stesso criterio
 * della fascia della pagina del gioco; `lastCompletedAt` è l'ultima partita completata («Ultima partita»), `inProgress`
 * una partita **non finita**: il server conta ogni stato prima di `Completed`, anche `Created` e `Setup`
 * (`LiveSessionStatusSets.Unfinished`), come la fascia «Riprendi» della pagina del gioco. Non è «iniziata»: la barra
 * della partita in corso (`in-progress-live-session.schemas`) vuole `InProgress` e `Paused`, la carta no.
 *
 * Le date arrivano da System.Text.Json: `2026-12-02T20:15:00Z`, con un offset, o senza (un `DateTime` di tipo non
 * specificato). Il client non le valida con `.datetime()`, che rifiuterebbe una delle forme e spegnerebbe la home per un
 * dettaglio di serializzazione: resta una stringa, e chi la legge usa {@link parseLastCompleted}.
 */

import { z } from 'zod';

import { DEFAULT_GAME_TINT, GameTintSchema } from '@/lib/games/game-tint';

export const LibraryHomeGameSchema = z.object({
  gameId: z.string(),
  isPrivate: z.boolean(),
  title: z.string(),
  // Una tinta che il client non conosce (il server ne ha una in più) non spegne la home: la tinta della casa.
  tint: GameTintSchema.catch(DEFAULT_GAME_TINT),
  coverUrl: z.string().nullable(),
  minPlayers: z.number().int().nullable(),
  maxPlayers: z.number().int().nullable(),
  rulesReady: z.boolean(),
  lastCompletedAt: z.string().nullable(),
  inProgress: z.boolean(),
});

export const LibraryHomeResponseSchema = z.object({
  games: z.array(LibraryHomeGameSchema),
});

export type LibraryHomeGame = z.infer<typeof LibraryHomeGameSchema>;
export type LibraryHomeResponse = z.infer<typeof LibraryHomeResponseSchema>;

/**
 * La data dell'ultima partita, o `null` se il gioco non ne ha o se la stringa non è una data. Non lancia mai: una data
 * illeggibile vale «mai giocato», non una pagina vuota.
 */
export function parseLastCompleted(value: string | null): Date | null {
  if (value === null) return null;
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? null : date;
}
