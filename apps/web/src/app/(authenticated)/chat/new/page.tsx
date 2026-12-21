/**
 * `/chat/new` — un indirizzo vecchio (#5367, tappa 3 di #5297, compito D5; D8, D-2 del piano).
 *
 * Era la pagina che faceva scegliere un gioco e creava il thread. La chat ora sta nel gioco, una per gioco, e il thread
 * nasce al primo invio. Questo indirizzo resta perché lo usano i link di oggi (il piè di pagina, la pagina di benvenuto,
 * gli admin, i segnalibri):
 * - con `?game` (o `?gameId`, dei link più vecchi; `?game` vince) → la chat del gioco, `/library/[gameId]/agent`. Un id
 *   di gioco privato va lì lo stesso: quella rotta lo passa a `/library/private/[id]/agent`;
 * - senza → `/library`, dove si sceglie il gioco.
 *
 * Gli altri parametri della pagina di prima (`kbIds`) non dicono più niente. Reindirizzamento sul server, deciso solo
 * sull'indirizzo: nessuna lettura, nessun rimbalzo, come `/sessions/new`.
 */

import { redirect } from 'next/navigation';

import { gameChatHref } from '@/lib/chat/game-chat-href';

interface NewChatRedirectProps {
  readonly searchParams: Promise<{ [key: string]: string | string[] | undefined }>;
}

/** Il primo valore di un parametro, senza spazi ai lati; `undefined` se manca o è vuoto. */
function firstValue(value: string | string[] | undefined): string | undefined {
  const first = Array.isArray(value) ? value[0] : value;
  return first?.trim() || undefined;
}

export default async function NewChatRedirect({
  searchParams,
}: NewChatRedirectProps): Promise<never> {
  const params = await searchParams;
  const gameId = firstValue(params.game) ?? firstValue(params.gameId);
  redirect(gameId ? gameChatHref({ kind: 'catalog', id: gameId }) : '/library');
}
