/**
 * #5315 (tappa 2 di #5297): la logica pura del foglio «Chi gioca?». Chi siede al tavolo e in che ordine, i nomi che il
 * foglio rifiuta prima di inviare, il punteggio di default dal toolkit del gioco e la richiesta che crea, fa sedere e
 * avvia la partita in un colpo solo (`POST /api/v1/live-sessions` con `startImmediately`).
 *
 * Il server fa comunque i suoi controlli (`CreateLiveSessionCommandValidator`: al più 10 giocatori, nomi di 1-50
 * caratteri; `SeedInitialPlayers` rende unici i nomi uguali): qui li si anticipa perché l'utente veda il motivo prima di
 * premere «Inizia la partita», invece di un 422 o di un «Marco (2)» che non ha scritto.
 *
 * Un nome ripetuto si rifiuta solo se uno dei due è un nome senza account (un ospite): quello si corregge. Due account
 * con lo stesso nome (due «Luca» fra i compagni, o un compagno che si chiama come l'utente) siedono entrambi, perché
 * un account non si rinomina: li distingue il server, con « (2)» (`RosterDisplayNames.Unique`). Nel foglio li distingue
 * il giorno dell'ultima partita insieme (`distinctLabels`), che al server non va.
 */

import { ApiError } from '@/lib/api/core/errors';
import type { CreateLiveSessionRequest } from '@/lib/api/schemas/live-sessions.schemas';
import type { ToolkitScoringDto } from '@/lib/api/schemas/toolkit.schemas';
import { formatShortDay } from '@/lib/format/short-day';
import { PLAYER_NAME_MAX_LENGTH } from '@/lib/session-live/player-name';

/** Un colore per giocatore, e i colori del dominio (`PlayerColor`) sono dieci: il tetto del validatore. */
export const MAX_PLAYERS = 10;

/** Le voci del punteggio di una partita: da 1 a 10, ciascuna di al più 50 caratteri (`SessionScoringConfig`). */
export const MAX_SCORING_DIMENSIONS = 10;
export const SCORING_DIMENSION_MAX_LENGTH = 50;

/** Il codice che il server dà alla quota esaurita (`QuotaExceededException`, `ApiExceptionHandlerMiddleware`). */
export const QUOTA_EXCEEDED_CODE = 'quota_exceeded';

/** Il gioco della partita: del catalogo o privato dell'utente. */
export interface WhoPlaysGameRef {
  readonly kind: 'catalog' | 'private';
  readonly id: string;
  readonly title: string;
}

export interface ScoringDimension {
  readonly name: string;
  readonly unit: string;
}

/** Senza un toolkit con un modello di punteggio: una voce sola, «Punti». */
export const DEFAULT_SCORING: readonly ScoringDimension[] = [{ name: 'Punti', unit: 'pts' }];

export interface SeatedPlayer {
  /** `user:<id>` per un account, `guest:<nome normalizzato>` per un ospite: un compagno si riconosce dalla chiave. */
  readonly key: string;
  readonly displayName: string;
  /** Solo per chi ha un account; un ospite non ha la proprietà. */
  readonly userId?: string;
  readonly role: 'host' | 'companion' | 'guest';
  /**
   * Solo per un compagno recente: il giorno dell'ultima partita insieme, che distingue due posti con lo stesso nome.
   * L'host e un ospite scritto a mano non hanno la proprietà.
   */
  readonly lastPlayedAt?: string;
}

/** Una persona con cui l'utente ha giocato di recente (`RecentCompanionDto`): `userId` null per un ospite. */
export interface CompanionRef {
  readonly userId: string | null;
  readonly displayName: string;
  /** L'ultima partita insieme (ISO 8601). */
  readonly lastPlayedAt?: string;
}

/** Il nome di una persona nel foglio, e il giorno che la distingue da un'altra con lo stesso nome. */
export interface PersonLabel {
  readonly name: string;
  /** Il giorno breve dell'ultima partita insieme, solo per chi ha lo stesso nome di un'altra persona dell'elenco. */
  readonly day: string | null;
}

/** `host-name`: il nome è quello dell'utente, che al tavolo si legge «Tu»; `duplicate`: quello di un altro giocatore. */
export type SeatError = 'empty' | 'too-long' | 'duplicate' | 'host-name' | 'full';

export interface SeatResult {
  /** Il tavolo dopo l'operazione; con un errore è lo stesso array di prima. */
  readonly players: readonly SeatedPlayer[];
  readonly error: SeatError | null;
}

export type ScoringError = 'none' | 'too-many' | 'empty-name' | 'too-long' | 'duplicate';

/** Senza spazi attorno e con quelli interni ridotti a uno: il nome che si manda. */
export function cleanName(name: string): string {
  return name.trim().replace(/\s+/g, ' ');
}

/** Il nome nella chiave di un ospite: uguale a meno di maiuscole e spazi, come il server raggruppa i nomi. */
function normalizeName(name: string): string {
  return cleanName(name).toLocaleLowerCase('it');
}

function userKey(userId: string): string {
  return `user:${userId}`;
}

function guestKey(name: string): string {
  return `guest:${normalizeName(name)}`;
}

/**
 * Il nome per dire se due persone si chiamano allo stesso modo agli occhi di chi legge: senza spazi attorno, con quelli
 * interni ridotti a uno, nella stessa forma Unicode («é» scritto in un carattere o in due) e senza maiuscole. Lo usano il
 * rifiuto di un nome ripetuto (`seatError`) e il giorno che distingue due persone con lo stesso nome (`distinctLabels`).
 * Non è la chiave di un ospite (`guestKey`), che resta quella con cui il server li raggruppa.
 */
function sameNameKey(name: string): string {
  return cleanName(name).normalize('NFC').toLocaleLowerCase('it');
}

/** La chiave con cui un compagno recente siede al tavolo: un tocco la cerca per sapere se toglierlo o farlo sedere. */
export function companionKey(companion: CompanionRef): string {
  return companion.userId ? userKey(companion.userId) : guestKey(companion.displayName);
}

export function hostSeat(self: {
  readonly userId: string;
  readonly displayName: string;
}): SeatedPlayer {
  return {
    key: userKey(self.userId),
    displayName: self.displayName,
    userId: self.userId,
    role: 'host',
  };
}

/**
 * Il primo motivo per cui `displayName` non può sedersi, o null. Il tavolo pieno viene prima del nome. `withAccount`:
 * chi si siede ha un account, e un nome uguale a quello di un altro account non è un errore (vedi in cima).
 */
function seatError(
  players: readonly SeatedPlayer[],
  displayName: string,
  withAccount = false
): SeatError | null {
  if (players.length >= MAX_PLAYERS) return 'full';
  const name = cleanName(displayName);
  if (name.length === 0) return 'empty';
  if (name.length > PLAYER_NAME_MAX_LENGTH) return 'too-long';
  // Il nome come lo vede chi legge (`sameNameKey`): il server confronta senza forma Unicode, e un ospite «José» scritto
  // in due caratteri accanto a un account «José» in uno si sarebbe seduto, con due «José» al tavolo e nessun « (2)».
  const key = sameNameKey(name);
  const namesake = players.find(
    p => sameNameKey(p.displayName) === key && !(withAccount && p.userId)
  );
  if (!namesake) return null;
  return namesake.role === 'host' ? 'host-name' : 'duplicate';
}

/** Un ospite senza account, per nome, in fondo al tavolo. */
export function addGuest(players: readonly SeatedPlayer[], name: string): SeatResult {
  const error = seatError(players, name);
  if (error) return { players, error };
  const displayName = cleanName(name);
  return {
    players: [...players, { key: guestKey(displayName), displayName, role: 'guest' }],
    error: null,
  };
}

/**
 * Un tocco su un compagno recente: se siede già lo toglie, altrimenti lo fa sedere in fondo, con il suo account se ne ha
 * uno. L'host non si toglie mai, nemmeno da un compagno che portasse il suo account.
 */
export function toggleCompanion(
  players: readonly SeatedPlayer[],
  companion: CompanionRef
): SeatResult {
  const key = companionKey(companion);
  const seated = players.find(p => p.key === key);
  if (seated?.role === 'host') return { players, error: 'duplicate' };
  if (seated) return { players: players.filter(p => p.key !== key), error: null };

  const error = seatError(players, companion.displayName, !!companion.userId);
  if (error) return { players, error };
  const displayName = cleanName(companion.displayName);
  const lastPlayed = companion.lastPlayedAt ? { lastPlayedAt: companion.lastPlayedAt } : {};
  const seat: SeatedPlayer = companion.userId
    ? { key, displayName, userId: companion.userId, role: 'companion', ...lastPlayed }
    : { key, displayName, role: 'guest', ...lastPlayed };
  return { players: [...players, seat], error: null };
}

/**
 * Come il foglio scrive ciascuna persona dell'elenco (i compagni recenti, o i posti al tavolo). Il nome del profilo non
 * è unico: chi ha lo stesso nome di un altro dell'elenco porta anche il giorno dell'ultima partita insieme, gli altri
 * solo il nome. Due con lo stesso nome e lo stesso giorno restano uguali: è il limite accettato (decisione 6 del
 * piano). Chi non ha un giorno (un ospite scritto a mano) resta col nome.
 */
export function distinctLabels(
  people: readonly { readonly displayName: string; readonly lastPlayedAt?: string }[],
  now: Date = new Date()
): PersonLabel[] {
  const counts = new Map<string, number>();
  for (const person of people) {
    const key = sameNameKey(person.displayName);
    counts.set(key, (counts.get(key) ?? 0) + 1);
  }
  return people.map(person => {
    const namesake = (counts.get(sameNameKey(person.displayName)) ?? 0) > 1;
    return {
      name: person.displayName,
      day: namesake && person.lastPlayedAt ? formatShortDay(person.lastPlayedAt, now) : null,
    };
  });
}

/** «Marco · 10 dic», o «Marco»: la persona in una riga, per i nomi accessibili. */
export function labelText(label: PersonLabel): string {
  return label.day ? `${label.name} · ${label.day}` : label.name;
}

/** Toglie un giocatore dal tavolo; l'host resta. */
export function removeSeat(players: readonly SeatedPlayer[], key: string): SeatedPlayer[] {
  return players.filter(p => p.key !== key || p.role === 'host');
}

/**
 * Il punteggio di default dai toolkit del gioco, o null. Per un gioco del catalogo è il primo toolkit pubblicato, cioè
 * quello che la pagina live applica (`useGameToolkit`; il server li ordina per versione, dalla più recente); per un gioco
 * privato è il primo toolkit, pubblicato o no, quello che il suo proprietario configura (`usePrivateToolkitEditor`). Ogni
 * voce prende l'unità del modello.
 */
export function scoringFromToolkits(
  kind: WhoPlaysGameRef['kind'],
  toolkits: readonly ToolkitScoringDto[]
): ScoringDimension[] | null {
  const toolkit = kind === 'catalog' ? toolkits.find(t => t.isPublished) : toolkits[0];
  const template = toolkit?.scoringTemplate;
  if (!template || template.dimensions.length === 0) return null;
  return template.dimensions.map(name => ({ name, unit: template.defaultUnit }));
}

/** Il primo motivo per cui il server rifiuterebbe queste voci, o null. */
export function checkScoring(dimensions: readonly ScoringDimension[]): ScoringError | null {
  if (dimensions.length === 0) return 'none';
  if (dimensions.length > MAX_SCORING_DIMENSIONS) return 'too-many';
  const names = dimensions.map(d => cleanName(d.name));
  if (names.some(n => n.length === 0)) return 'empty-name';
  if (names.some(n => n.length > SCORING_DIMENSION_MAX_LENGTH)) return 'too-long';
  // Il server tiene le unità in un dizionario che ignora le maiuscole: due voci uguali a meno di quelle lo romperebbero.
  const normalized = names.map(n => n.toLocaleLowerCase('it'));
  if (new Set(normalized).size !== normalized.length) return 'duplicate';
  return null;
}

/**
 * La richiesta che crea la partita, fa sedere il tavolo nell'ordine dato (l'host per primo, che il dominio fa Host) e la
 * avvia. Le voci del punteggio partono sempre, così client e server non hanno due default.
 */
export function buildCreateSessionRequest(
  game: WhoPlaysGameRef,
  players: readonly SeatedPlayer[],
  dimensions: readonly ScoringDimension[]
): CreateLiveSessionRequest {
  const cleaned = dimensions.map(d => ({ name: cleanName(d.name), unit: d.unit.trim() }));
  return {
    gameName: game.title,
    ...(game.kind === 'catalog' ? { gameId: game.id } : { privateGameId: game.id }),
    initialPlayers: players.map(p =>
      p.userId ? { displayName: p.displayName, userId: p.userId } : { displayName: p.displayName }
    ),
    startImmediately: true,
    scoringDimensions: cleaned.map(d => d.name),
    dimensionUnits: Object.fromEntries(cleaned.map(d => [d.name, d.unit])),
  };
}

/**
 * Cosa fare con la quota delle partite esaurita, senza piani né offerte d'acquisto (#5286, #5397). La dicono il foglio
 * «Chi gioca?» e la creazione di una campagna (`campaign-errors.ts`).
 */
export const CLOSE_ONE_TO_START_ANOTHER = "Chiudine una per iniziarne un'altra.";

/**
 * La quota delle partite esaurita, riconosciuta dal codice della risposta e non dal suo testo.
 *
 * `quota_exceeded` è anche il codice della libreria piena (#5397): questa funzione la riconosce solo sulle chiamate che
 * avviano una partita, dove è l'unica quota che il server controlla.
 */
export function isSessionQuotaError(error: unknown): boolean {
  return error instanceof ApiError && error.code === QUOTA_EXCEEDED_CODE;
}

/**
 * Il codice di un posto il cui account non c'è più (`CreateLiveSessionCommandHandler`, 422): un compagno ha cancellato
 * l'account mentre la lista dei compagni era in cache.
 */
export const PLAYER_NOT_FOUND_CODE = 'player_not_found';

/** Un giocatore del tavolo senza più un account, riconosciuto dal codice della risposta. */
export function isPlayerGoneError(error: unknown): boolean {
  return error instanceof ApiError && error.code === PLAYER_NOT_FOUND_CODE;
}
