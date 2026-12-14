/**
 * Il giocatore «io» di chi avvia una partita (#4750; dal #5315 il foglio «Chi gioca?», l'unico modo di avviarne una
 * fuori dalle serate).
 *
 * Chi crea una partita di solito ci gioca. I wizard di prima scrivevano ogni giocatore per nome, senza
 * `userId`: la partita non risultava giocata da nessun account, e restava fuori da storico,
 * statistiche e classifiche, che leggono il giocatore collegato (`RecordPlayer.UserId`).
 * Il creatore siede come host, collegato al suo account.
 */

import { useMemo } from 'react';

import { useCurrentUser } from '@/hooks/queries/useCurrentUser';
import { clampPlayerName } from '@/lib/session-live/player-name';

export interface SelfPlayer {
  userId: string;
  displayName: string;
}

/**
 * Il nome del profilo; per chi non l'ha, il nome neutro che i wizard davano al primo giocatore, «Giocatore 1».
 * Il nome va a tutti i partecipanti della partita: dall'email non si ricava niente.
 * Un profilo arriva fino a 128 caratteri e un posto al tavolo ne prende 50 (#5150): il nome è tagliato.
 */
export function selfDisplayName(displayName?: string | null): string {
  return clampPlayerName(displayName?.trim() || 'Giocatore 1');
}

/** `null` finché l'utente non è noto: il tavolo aspetta, senza collegare nessuno. */
export function useSelfPlayer(): SelfPlayer | null {
  const { data: user } = useCurrentUser();
  const id = user?.id;
  const displayName = user?.displayName;

  return useMemo(
    () => (id ? { userId: id, displayName: selfDisplayName(displayName) } : null),
    [id, displayName]
  );
}
