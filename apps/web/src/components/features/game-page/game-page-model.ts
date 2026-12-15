/**
 * #5315 (tappa 2 di #5297): i dati della pagina del gioco, una sola per i giochi del catalogo nella libreria
 * (`/library/[gameId]`) e per quelli privati (`/library/private/[id]`). Due costruttori puri, uno per fonte; la pagina
 * (`GamePage`) legge solo questo modello, e cambia comportamento solo dove i due tipi lo cambiano davvero.
 *
 * Cosa cambia col tipo:
 * - «Chiedi alle regole» con le regole pronte: la chat del gioco (decisione 10 del piano, #5367), `/library/[id]/agent`
 *   per il catalogo e `/library/private/[id]/agent` per il privato: una chat per gioco, scritta da `gameChatHref`.
 * - Il caricamento del PDF: la pagina dei documenti (`/library/[id]/kb`) per il catalogo; per il privato il caricamento
 *   in linea della sezione «Regole e documenti», come oggi.
 * - La copertina personale si cambia solo per un gioco del catalogo nella libreria: `POST /api/v1/library/{id}/cover`
 *   cerca la voce di libreria del catalogo, e per un gioco privato risponde 403.
 * - Il possesso si dichiara solo per un gioco del catalogo, e non dalla lista dei desideri, dove il dominio lo rifiuta
 *   (`UserLibraryEntry.DeclareOwnership`). Il proprietario di un gioco privato ne legge già le regole (RAG, regola 4).
 *   Per questo lo stato delle regole che la pagina dice (`pageRulesStatus`) dipende anche dal possesso.
 */

import { catalogViewHref } from '@/app/(authenticated)/games/[id]/_lib/game-detail-route';
import type { LibraryGameDetail } from '@/hooks/queries/useLibrary';
import type { PrivateGameDto } from '@/lib/api/schemas/private-games.schemas';
import { gameChatHref } from '@/lib/chat/game-chat-href';
import { decodeHtmlEntities } from '@/lib/format/html-entities';
import type { GameRulesStatus, PageRulesStatus } from '@/lib/games/game-rules-status';
import type { GameTint } from '@/lib/games/game-tint';

export type GamePageKind = 'catalog' | 'private';

/**
 * Il possesso del gioco, per le regole bloccate (il 404 della lettura dello stato, RAG regola 3):
 * - `declarable`: un gioco del catalogo nella libreria; la pagina offre la dichiarazione;
 * - `wishlist`: un gioco del catalogo nella lista dei desideri; il dominio rifiuta la dichiarazione;
 * - `none`: un gioco privato; non c'è niente da dichiarare, il proprietario ne legge le regole (RAG regola 4).
 */
export type GamePageOwnership = 'declarable' | 'wishlist' | 'none';

/** Una voce delle informazioni del gioco, per esempio `{ label: 'Età', value: '10+' }`. */
export interface GamePageSpec {
  readonly label: string;
  readonly value: string;
}

/** I link che cambiano col tipo del gioco; `null` dove quel tipo non ne ha uno. */
export interface GamePageLinks {
  /** «Chiedi alle regole» con le regole pronte: la chat del gioco, del catalogo o privato. */
  readonly chat: string;
  /** Dove si carica il PDF delle regole. Null: il gioco privato lo carica nella sua sezione dei documenti. */
  readonly upload: string | null;
  /** «Gestisci ›» della sezione «Regole e documenti». */
  readonly documents: string | null;
  /** «Vedi nel catalogo ›»: la pagina del catalogo, che con `vista=catalogo` non rimanda qui (decisione 12). */
  readonly catalog: string | null;
  /** «Strumenti» del gioco privato: la configurazione del suo toolkit. */
  readonly toolkitSetup: string | null;
}

export interface GamePageModel {
  readonly kind: GamePageKind;
  /** L'id del gioco: del catalogo (`SharedGame`) o privato. Mai quello della voce di libreria. */
  readonly id: string;
  readonly title: string;
  /** La tinta del gioco; null: la tinta della casa. */
  readonly tint: GameTint | null;
  /** La copertina dal nostro storage; null: il segnaposto. */
  readonly coverUrl: string | null;
  /** La riga della fascia: «1–5 giocatori · 70 min», o «gioco privato · …». */
  readonly meta: string;
  /** La descrizione come testo, con le entità HTML già decodificate; null: il gioco non ne ha una. */
  readonly description: string | null;
  /** Giocatori, durata, età, anno: solo quelli che il gioco ha. */
  readonly specs: readonly GamePageSpec[];
  readonly links: GamePageLinks;
  /** La copertina personale si può cambiare, e `custom` dice se ce n'è già una. Null: non si cambia. */
  readonly cover: { readonly custom: boolean } | null;
  /** Il possesso, per ciò che la pagina dice e fa quando le regole sono bloccate. */
  readonly ownership: GamePageOwnership;
}

/**
 * Lo stato delle regole come lo dice la pagina. Le regole bloccate chiedono la dichiarazione di possesso solo dove la
 * pagina la può raccogliere: per un gioco nella lista dei desideri sono `owners-only`. Per un gioco privato un 404 non è
 * uno stato che la pagina sa spiegare (il proprietario ne legge le regole): è uno stato non noto, come un guasto.
 */
export function pageRulesStatus(
  status: GameRulesStatus | undefined,
  ownership: GamePageOwnership
): PageRulesStatus | undefined {
  if (status !== 'locked') return status;
  switch (ownership) {
    case 'declarable':
      return 'locked';
    case 'wishlist':
      return 'owners-only';
    case 'none':
      return undefined;
  }
}

/** Cosa fa «Chiedi alle regole» (decisione 9 del piano). */
export type AskRulesAction = 'chat' | 'wait' | 'upload' | 'declare' | 'owners-only';

const ASK_ACTION: Record<PageRulesStatus, AskRulesAction> = {
  ready: 'chat',
  processing: 'wait',
  missing: 'upload',
  locked: 'declare',
  'owners-only': 'owners-only',
};

/**
 * Dallo stato delle regole all'azione di «Chiedi alle regole»: la chat; l'avviso che le regole sono in preparazione;
 * l'avviso che servono le regole, con il caricamento; la dichiarazione di possesso; l'avviso che le regole sono di chi
 * ha il gioco.
 *
 * Uno stato non noto apre la chat. La prima lettura in corso la pagina la aspetta (`GamePage`): qui arriva solo una
 * lettura fallita per un guasto che non è il 404. La chat non controlla la prontezza prima della domanda: se non può
 * rispondere lo dice dopo, con il suo messaggio. Un avviso o un caricamento proposti a caso direbbero invece una cosa che
 * non sappiamo.
 */
export function askRulesAction(status: PageRulesStatus | undefined): AskRulesAction {
  return status ? ASK_ACTION[status] : 'chat';
}

/**
 * La vista toolkit della partita in corso (decisione 13), per i giochi del catalogo. Il gioco privato non ne ha una:
 * «Strumenti» porta alla configurazione del suo toolkit.
 */
export function toolkitSessionHref(
  model: Pick<GamePageModel, 'kind' | 'id'>,
  sessionId: string
): string | null {
  return model.kind === 'catalog' ? `/library/${model.id}/toolkit/${sessionId}` : null;
}

function present(value: string | null | undefined): string | null {
  const trimmed = value?.trim();
  return trimmed ? trimmed : null;
}

/**
 * La descrizione come testo: quella del catalogo arriva dall'importazione esterna con le entità HTML ancora scritte
 * (`Alliance&rsquo;s`), e chi la mostra riceve i caratteri, mai l'HTML. Decodificata prima di togliere gli spazi, così
 * una descrizione di soli `&nbsp;` non è una descrizione.
 */
function descriptionText(value: string | null | undefined): string | null {
  return present(value == null ? value : decodeHtmlEntities(value));
}

/** «1–5», «4», «da 2», «fino a 6»: il numero dei giocatori senza la parola. */
function playersRange(min: number | null, max: number | null): string | null {
  if (min != null && max != null) return min === max ? `${min}` : `${min}–${max}`;
  if (min != null) return `da ${min}`;
  if (max != null) return `fino a ${max}`;
  return null;
}

/** «1–5 giocatori», «1 giocatore», «da 2 giocatori». */
function playersLabel(min: number | null, max: number | null): string | null {
  const range = playersRange(min, max);
  if (range === null) return null;
  return min === 1 && max === 1 ? '1 giocatore' : `${range} giocatori`;
}

function minutesLabel(minutes: number | null | undefined): string | null {
  return minutes != null && minutes > 0 ? `${minutes} min` : null;
}

interface GameFacts {
  readonly minPlayers: number | null;
  readonly maxPlayers: number | null;
  readonly playingTimeMinutes: number | null | undefined;
  readonly minAge: number | null | undefined;
  readonly year: number | null | undefined;
}

function specsOf(facts: GameFacts): GamePageSpec[] {
  const entries: Array<[string, string | null]> = [
    ['Giocatori', playersRange(facts.minPlayers, facts.maxPlayers)],
    ['Durata', minutesLabel(facts.playingTimeMinutes)],
    ['Età', facts.minAge != null && facts.minAge > 0 ? `${facts.minAge}+` : null],
    ['Anno', facts.year != null ? `${facts.year}` : null],
  ];
  return entries.flatMap(([label, value]) => (value === null ? [] : [{ label, value }]));
}

function metaOf(parts: ReadonlyArray<string | null>): string {
  return parts.filter((part): part is string => part !== null).join(' · ');
}

/** Un gioco del catalogo nella libreria dell'utente, dal dettaglio che `useLibraryGameDetail` compone. */
export function gamePageModelFromLibrary(detail: LibraryGameDetail): GamePageModel {
  const id = detail.gameId;
  return {
    kind: 'catalog',
    id,
    title: detail.gameTitle,
    tint: detail.tint ?? null,
    coverUrl: present(detail.gameImageUrl) ?? present(detail.gameIconUrl),
    meta: metaOf([
      playersLabel(detail.minPlayers, detail.maxPlayers),
      minutesLabel(detail.playingTimeMinutes),
    ]),
    description: descriptionText(detail.description),
    specs: specsOf({
      minPlayers: detail.minPlayers,
      maxPlayers: detail.maxPlayers,
      playingTimeMinutes: detail.playingTimeMinutes,
      minAge: detail.minAge,
      year: detail.gameYearPublished,
    }),
    links: {
      chat: gameChatHref({ kind: 'catalog', id }),
      upload: `/library/${id}/kb`,
      documents: `/library/${id}/kb`,
      catalog: catalogViewHref(id),
      toolkitSetup: null,
    },
    cover: { custom: Boolean(detail.customCoverR2Key) },
    ownership: detail.currentState === 'Wishlist' ? 'wishlist' : 'declarable',
  };
}

/** Un gioco privato dell'utente (`GET /api/v1/private-games/{id}`). */
export function gamePageModelFromPrivate(game: PrivateGameDto): GamePageModel {
  return {
    kind: 'private',
    id: game.id,
    title: game.title,
    tint: game.tint,
    coverUrl: present(game.imageUrl) ?? present(game.thumbnailUrl),
    meta: metaOf([
      'gioco privato',
      playersLabel(game.minPlayers, game.maxPlayers),
      minutesLabel(game.playingTimeMinutes),
    ]),
    description: descriptionText(game.description),
    specs: specsOf({
      minPlayers: game.minPlayers,
      maxPlayers: game.maxPlayers,
      playingTimeMinutes: game.playingTimeMinutes,
      minAge: game.minAge,
      year: game.yearPublished,
    }),
    links: {
      chat: gameChatHref({ kind: 'private', id: game.id }),
      upload: null,
      documents: null,
      catalog: null,
      toolkitSetup: `/library/private/${game.id}/toolkit/configure`,
    },
    cover: null,
    ownership: 'none',
  };
}
