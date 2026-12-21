/**
 * Chat & Knowledge Base API Schemas (FE-IMP-005)
 *
 * Zod schemas for validating KnowledgeBase bounded context responses.
 * Covers: ChatThreads, Messages, RuleSpec Comments, Cache Stats
 */

import { z } from 'zod';

import { GameIdString } from './common.schemas';

// ========== Chat Messages ==========

export const ChatMessageResponseSchema = z.object({
  id: z.string().uuid(),
  chatId: z.string().uuid(),
  userId: z.string().uuid().nullable(),
  level: z.string().min(1),
  content: z.string(),
  sequenceNumber: z.number().int().nonnegative(),
  createdAt: z.string().datetime({ offset: true }),
  updatedAt: z.string().datetime({ offset: true }).nullable(),
  isDeleted: z.boolean(),
  deletedAt: z.string().datetime({ offset: true }).nullable(),
  deletedByUserId: z.string().uuid().nullable(),
  isInvalidated: z.boolean(),
  metadataJson: z.string().nullable(),
});

export type ChatMessageResponse = z.infer<typeof ChatMessageResponseSchema>;

// ========== Chat Threads ==========

/**
 * #5367: a place in a manual an answer refers to. A pointer, never the text: the page opens through the PDF the
 * reader is allowed to download. `page` is 1-based, or null when the passage has no known page.
 */
export const ManualReferenceSchema = z.object({
  pdfId: z.string().uuid(),
  page: z.number().int().positive().nullable(),
});

export type ManualReference = { readonly pdfId: string; readonly page: number | null };

/**
 * A broken reference must not make the whole thread unreadable: the server writes the list, but a message saved by an
 * older build, or a fallback on a vector id, can leave an entry that is not a PDF pointer. It is dropped and the
 * others stay; a message without the list, or with `null`, has none.
 */
function validManualReferences(raw: readonly unknown[] | null | undefined): ManualReference[] {
  return (raw ?? []).flatMap(item => {
    const reference = ManualReferenceSchema.safeParse(item);
    return reference.success ? [reference.data] : [];
  });
}

export const ChatThreadMessageDtoSchema = z
  .object({
    // #4168: l'id che il backend manda (ChatMessageDto.Id); vedi la trasformazione sotto.
    id: z.string().uuid().optional(),
    content: z.string().min(1),
    role: z.string().min(1),
    timestamp: z.string().datetime({ offset: true }),
    backendMessageId: z.string().uuid().optional(),
    endpoint: z.string().optional(),
    gameId: GameIdString.optional(),
    // Note: Keep in sync with FEEDBACK_OUTCOMES in @/lib/constants/feedback
    feedback: z.enum(['helpful', 'not-helpful', 'incorrect']).nullable().optional(),
    // Populated by BE on assistant messages; null on user messages. R1 — Task 5-FE #2500.
    citationsJson: z.string().nullable().optional(),
    // #5315: a deleted message stays in the thread with its text (ChatMessageDto.IsDeleted, always written by the BE).
    // Optional for a payload or a fixture without it: absent reads as not deleted.
    isDeleted: z.boolean().optional(),
    // #5367: where in the manual the answer comes from. Entries of any shape here; the transform below keeps
    // only the valid ones, so a broken reference never fails the thread.
    references: z.array(z.unknown()).nullish(),
  })
  // #4168: i consumatori leggono l'id del messaggio salvato come `backendMessageId`, che il backend
  // non manda: lo manda come `id`. Senza questa riga l'id si perdeva nel parsing, ogni consumatore
  // ricadeva su un id inventato e il feedback partiva con quello.
  .transform(({ id, references, ...message }) => ({
    ...message,
    backendMessageId: message.backendMessageId ?? id,
    references: validManualReferences(references),
  }));

export type ChatThreadMessageDto = z.infer<typeof ChatThreadMessageDtoSchema>;

export const ChatThreadDtoSchema = z.object({
  id: z.string().uuid(),
  // Il gioco del thread, del catalogo o privato che sia.
  gameId: GameIdString.nullable(),
  // #4244: lo stesso id quando il gioco è privato. Serve a chi deve chiederne i dati, perché le
  // rotte dei giochi del catalogo non conoscono i giochi privati.
  privateGameId: GameIdString.nullable().optional(),
  agentId: z.string().uuid().nullable().optional(),
  agentType: z.string().nullable().optional(),
  title: z.string().nullable(),
  createdAt: z.string().datetime({ offset: true }),
  lastMessageAt: z.string().datetime({ offset: true }).nullable(),
  messageCount: z.number().int().nonnegative(),
  messages: z.array(ChatThreadMessageDtoSchema),
});

export type ChatThreadDto = z.infer<typeof ChatThreadDtoSchema>;

// ========== RuleSpec Comments ==========

export const RuleSpecCommentSchema: z.ZodType<RuleSpecComment> = z.lazy(() =>
  z.object({
    id: z.string().uuid(),
    gameId: GameIdString,
    version: z.string().min(1),
    atomId: z.string().nullable(),
    lineNumber: z.number().int().nullable(),
    lineContext: z.string().nullable(),
    parentCommentId: z.string().uuid().nullable(),
    replies: z.array(RuleSpecCommentSchema),
    userId: z.string().uuid().nullable(), // #5369: null when the author's account was deleted
    userDisplayName: z.string().min(1),
    commentText: z.string().min(1),
    isResolved: z.boolean(),
    resolvedByUserId: z.string().uuid().nullable(),
    resolvedByDisplayName: z.string().nullable(),
    resolvedAt: z.string().datetime({ offset: true }).nullable(),
    mentionedUserIds: z.array(z.string().uuid()),
    createdAt: z.string().datetime({ offset: true }),
    updatedAt: z.string().datetime({ offset: true }).nullable(),
  })
);

export type RuleSpecComment = {
  id: string;
  gameId: string;
  version: string;
  atomId: string | null;
  lineNumber: number | null;
  lineContext: string | null;
  parentCommentId: string | null;
  replies: RuleSpecComment[];
  userId: string | null; // #5369: null when the author's account was deleted
  userDisplayName: string;
  commentText: string;
  isResolved: boolean;
  resolvedByUserId: string | null;
  resolvedByDisplayName: string | null;
  resolvedAt: string | null;
  mentionedUserIds: string[];
  createdAt: string;
  updatedAt: string | null;
};

export const RuleSpecCommentsResponseSchema = z.object({
  gameId: GameIdString,
  version: z.string().min(1),
  comments: z.array(RuleSpecCommentSchema),
  totalComments: z.number().int().nonnegative(),
});

export type RuleSpecCommentsResponse = z.infer<typeof RuleSpecCommentsResponseSchema>;

// ========== Cache Statistics ==========

export const TopQuestionSchema = z.object({
  questionHash: z.string().min(1),
  hitCount: z.number().int().nonnegative(),
  missCount: z.number().int().nonnegative(),
  lastHitAt: z.string().datetime({ offset: true }).nullable(),
});

export type TopQuestion = z.infer<typeof TopQuestionSchema>;

export const CacheStatsSchema = z.object({
  totalHits: z.number().int().nonnegative(),
  totalMisses: z.number().int().nonnegative(),
  hitRate: z.number().min(0).max(1),
  totalKeys: z.number().int().nonnegative(),
  cacheSizeBytes: z.number().int().nonnegative(),
  topQuestions: z.array(TopQuestionSchema),
});

export type CacheStats = z.infer<typeof CacheStatsSchema>;
