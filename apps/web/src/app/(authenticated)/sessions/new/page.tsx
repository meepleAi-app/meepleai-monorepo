/**
 * `/sessions/new` — un indirizzo vecchio (#5315, tappa 2 di #5297, decisione 11 del piano).
 *
 * Era la pagina dei wizard di creazione: uno su desktop, uno su telefono e la «Serata di Gioco», che non creava
 * nessuna serata. Una partita ora si avvia in un modo solo: il foglio «Chi gioca?» della pagina del gioco. Questo
 * indirizzo resta perché lo usano i link di oggi (le azioni «nuova partita» senza un gioco, i segnalibri):
 * - con `?gameId` → `/library/[gameId]?play=1`, la pagina del gioco con il foglio aperto. Un id di gioco privato va lì
 *   lo stesso: `/library/[gameId]` lo passa a `/library/private/[id]` con il suo `?play=1`;
 * - senza → `/library`, dove si sceglie il gioco.
 *
 * Gli altri parametri dei wizard (`gameName`, `toolkitId`) non dicono più niente. Reindirizzamento sul server (307),
 * deciso solo sull'indirizzo: nessuna lettura, nessun rimbalzo.
 */

import { redirect } from 'next/navigation';

interface NewSessionRedirectProps {
  readonly searchParams: Promise<{ [key: string]: string | string[] | undefined }>;
}

function firstValue(value: string | string[] | undefined): string | undefined {
  return Array.isArray(value) ? value[0] : value;
}

export default async function NewSessionRedirect({
  searchParams,
}: NewSessionRedirectProps): Promise<never> {
  const gameId = firstValue((await searchParams).gameId)?.trim();
  redirect(gameId ? `/library/${encodeURIComponent(gameId)}?play=1` : '/library');
}
