/**
 * Gli indirizzi della chat del gioco (#5367, tappa 3 di #5297, compito C1, decisione K4 del piano).
 *
 * La chat sta a `/library/[gameId]/agent` per un gioco del catalogo e a `/library/private/[id]/agent` per uno privato:
 * una per gioco, uguale su telefono e desktop. Qui si compongono e si leggono tutti gli indirizzi che la riguardano, e
 * in un posto solo, perché li usano la pagina del gioco, il librogame, l'elenco delle conversazioni, l'hub della
 * libreria e le rotte di rimando (`/chat/new`, `/chat/[threadId]`), non solo la chat.
 *
 * Quale conversazione si apre lo dicono due parametri:
 * - `?thread=<id>` riapre quel thread;
 * - `?new=1` apre una conversazione nuova.
 * Senza nessuno dei due si riapre l'ultima.
 */

import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';

/** Il gioco di una chat: del catalogo o privato dell'utente. */
export interface ChatGameRef {
  readonly kind: 'catalog' | 'private';
  readonly id: string;
}

/** Quale conversazione aprire: una precisa (`thread`) o una nuova (`fresh`). Senza opzioni, l'ultima. */
export type GameChatHrefOptions = { readonly thread: string } | { readonly fresh: true };

/** `?thread=`: l'id del thread da riaprire. */
export const CHAT_THREAD_PARAM = 'thread';

/** `?new=1`: una conversazione nuova. */
export const CHAT_NEW_PARAM = 'new';

/** Il valore di `?new=` che apre una conversazione nuova. */
const CHAT_NEW_VALUE = '1';

/** `/library/{id}` o `/library/private/{id}`. L'id si codifica: non deve poter uscire dal suo segmento. */
function gameBasePath(game: ChatGameRef): string {
  const id = encodeURIComponent(game.id);
  return game.kind === 'private' ? `/library/private/${id}` : `/library/${id}`;
}

/** La pagina del gioco: `/library/{id}` per il catalogo, `/library/private/{id}` per un gioco privato. */
export function gamePageHref(game: ChatGameRef): string {
  return gameBasePath(game);
}

/** La chat del gioco, con la conversazione da aprire se ce n'è una: `?thread=<id>` o `?new=1`. */
export function gameChatHref(game: ChatGameRef, options?: GameChatHrefOptions): string {
  const chat = `${gameBasePath(game)}/agent`;
  if (!options) return chat;
  if ('thread' in options) {
    return `${chat}?${CHAT_THREAD_PARAM}=${encodeURIComponent(options.thread)}`;
  }
  return `${chat}?${CHAT_NEW_PARAM}=${CHAT_NEW_VALUE}`;
}

/**
 * La chat del gioco di un thread, riaperta su quel thread. `null` se il thread non ha un gioco.
 *
 * `privateGameId` vince su `gameId`: per un gioco privato i due coincidono (`chat.schemas.ts`, #4244), e solo il
 * secondo dice che la chat è a `/library/private/…` e non a `/library/…`.
 */
export function threadChatHref(
  thread: Pick<ChatThreadDto, 'id' | 'gameId' | 'privateGameId'>
): string | null {
  if (thread.privateGameId) {
    return gameChatHref({ kind: 'private', id: thread.privateGameId }, { thread: thread.id });
  }
  if (thread.gameId) {
    return gameChatHref({ kind: 'catalog', id: thread.gameId }, { thread: thread.id });
  }
  return null;
}

/** Quale conversazione apre la chat: l'ultima, una precisa o una nuova. */
export type ThreadSelection =
  | { readonly kind: 'latest' }
  | { readonly kind: 'thread'; readonly id: string }
  | { readonly kind: 'new' };

const LATEST: ThreadSelection = { kind: 'latest' };
const NEW: ThreadSelection = { kind: 'new' };

/**
 * Cosa dicono i parametri dell'indirizzo. `?thread=` vince su `?new=1`: chi nomina un thread vuole riaprirlo. Un
 * `thread` vuoto non nomina niente. `params` può essere `null` (`useSearchParams` lo è fuori da una pagina).
 */
export function threadSelectionFromParams(
  params: { get(name: string): string | null } | null
): ThreadSelection {
  const thread = params?.get(CHAT_THREAD_PARAM);
  if (thread) return { kind: 'thread', id: thread };
  if (params?.get(CHAT_NEW_PARAM) === CHAT_NEW_VALUE) return NEW;
  return LATEST;
}
