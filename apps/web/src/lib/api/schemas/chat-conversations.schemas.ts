/**
 * «Le tue conversazioni»: l'elenco dei thread dell'utente, ciascuno col suo gioco (#5367, tappa 3 di #5297, D9).
 *
 * `GET /api/v1/chat-threads/conversations` (A9) manda una pagina di righe dalla più recente, senza i thread vuoti,
 * senza quelli dell'assistente in partita e senza quelli su un gioco cancellato. Il gioco arriva con `isPrivate`; qui
 * diventa un `ChatGameRef` (`kind`), la forma che chiedono gli indirizzi della chat (K10). Il titolo da mostrare non è un
 * campo: lo decide `conversationTitle` (`title`, altrimenti `firstQuestion`).
 */

import { z } from 'zod';

import type { ChatGameRef } from '@/lib/chat/game-chat-href';
import { GameTintSchema, type GameTint } from '@/lib/games/game-tint';

import { GameIdString } from './common.schemas';

export type ConversationSummary = {
  readonly id: string;
  /** Il titolo dato con «Rinomina»; `null` finché nessuno l'ha dato. */
  readonly title: string | null;
  /** La prima domanda non cancellata; `null` se non ce n'è. */
  readonly firstQuestion: string | null;
  readonly lastMessageAt: string;
  readonly game: ChatGameRef & {
    readonly title: string;
    /** La tinta del gioco; `null` per un nome che il client non conosce. */
    readonly tint: GameTint | null;
    /** La copertina; `null` se manca. */
    readonly coverUrl: string | null;
  };
};

const ConversationGameSchema = z
  .object({
    id: GameIdString,
    isPrivate: z.boolean(),
    title: z.string(),
    // Un nome fuori dall'elenco chiuso non fa cadere la riga: vale la tinta della casa, che sceglie chi la mostra.
    tint: GameTintSchema.nullable().catch(null),
    coverUrl: z.string().nullish(),
  })
  .transform(({ isPrivate, coverUrl, ...game }) => ({
    ...game,
    kind: isPrivate ? ('private' as const) : ('catalog' as const),
    // Una copertina vuota è una copertina che manca.
    coverUrl: coverUrl?.trim() ? coverUrl : null,
  }));

export const ConversationSummarySchema: z.ZodType<ConversationSummary> = z.object({
  id: z.string().uuid(),
  title: z.string().nullable(),
  firstQuestion: z.string().nullable(),
  lastMessageAt: z.string().datetime({ offset: true }),
  game: ConversationGameSchema,
});

export type ConversationList = {
  readonly items: readonly ConversationSummary[];
  /** Tutte le conversazioni dell'utente, anche quelle oltre la pagina. */
  readonly totalCount: number;
  readonly page: number;
  readonly pageSize: number;
};

export const ConversationListSchema: z.ZodType<ConversationList> = z.object({
  items: z.array(ConversationSummarySchema),
  totalCount: z.number().int().nonnegative(),
  page: z.number().int().positive(),
  pageSize: z.number().int().positive(),
});
