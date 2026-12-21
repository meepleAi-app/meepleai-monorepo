/**
 * What the app says when the server refuses a game (#5397).
 *
 * The server's texts are in English and, until #5397, offered a plan to buy (#5286). The two limits of the plan are
 * recognized by the code of the answer, never by its text, and said in the app's own words, taken from `/pricing`
 * («giochi in libreria», «giochi privati»). Any other refusal keeps the server's message, as before.
 */

import { ApiError } from '@/lib/api/core/errors';

/** The library full: 400 `quota_exceeded` from `POST /api/v1/library/games/{id}` (`AddGameToLibraryCommandHandler`). */
export const LIBRARY_QUOTA_EXCEEDED_CODE = 'quota_exceeded';

/** The private games at the limit: 402 from `POST /api/v1/private-games` (`PrivateGameQuotaExceededException`). */
export const PRIVATE_GAME_QUOTA_EXCEEDED_CODE = 'PRIVATE_GAME_QUOTA_EXCEEDED';

export const LIBRARY_FULL_MESSAGE =
  'Hai raggiunto il limite di giochi in libreria del tuo piano. Togline uno per aggiungerne un altro.';

export const PRIVATE_GAMES_FULL_MESSAGE =
  'Hai raggiunto il limite di giochi privati del tuo piano. Cancellane uno per aggiungerne un altro.';

const ADD_TO_LIBRARY_FAILED = 'Impossibile aggiungere il gioco. Riprova.';

/** The library full, recognized by the code of the answer of `POST /api/v1/library/games/{id}`. */
export function isLibraryQuotaError(error: unknown): boolean {
  return error instanceof ApiError && error.code === LIBRARY_QUOTA_EXCEEDED_CODE;
}

/** The toast of a refused «Aggiungi alla libreria». */
export function addToLibraryErrorMessage(error: unknown): string {
  if (isLibraryQuotaError(error)) {
    return LIBRARY_FULL_MESSAGE;
  }
  return error instanceof Error ? error.message : ADD_TO_LIBRARY_FAILED;
}

/** The private games at the limit, recognized by the code of the answer. */
export function isPrivateGameQuotaError(error: unknown): boolean {
  return error instanceof ApiError && error.code === PRIVATE_GAME_QUOTA_EXCEEDED_CODE;
}
