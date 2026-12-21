/**
 * Chat Client (FE-IMP-005)
 *
 * Modular client for KnowledgeBase bounded context (Chat).
 * Covers: ChatThreads, Messages, RuleSpec Comments, Cache Management, Export
 */

import { z } from 'zod';

import { throwIfQaTooManyRequests } from '@/components/chat-unified/qaStreamErrors';
import type { AnswerIntent } from '@/lib/chat/answer-intent';
import type { FeedbackOutcome } from '@/lib/constants/feedback';

import { downloadFile, getApiBase } from '../core/httpClient';
import {
  ChatThreadDtoSchema,
  ConversationListSchema,
  RuleSpecCommentsResponseSchema,
  RuleSpecCommentSchema,
  CacheStatsSchema,
  type ChatThreadDto,
  type ConversationList,
  type RuleSpecCommentsResponse,
  type RuleSpecComment,
  type CacheStats,
} from '../schemas';

import type { HttpClient } from '../core/httpClient';

export interface CreateChatClientParams {
  httpClient: HttpClient;
}

/** `GET /chat-threads?gameId=`: the threads of one game, with their messages. */
const ThreadsByGameResponseSchema = z.object({
  threads: z.array(ChatThreadDtoSchema),
  count: z.number(),
});

export interface CreateChatThreadRequest {
  gameId?: string | null;
  agentId?: string | null;
  /** #5367: the style of the answers, chosen before the first question. The server stores it as the thread's `agentType`. */
  agentType?: AnswerIntent | null;
  title?: string | null;
  initialMessage?: string | null;
  selectedKnowledgeBaseIds?: string[] | null;
}

export interface AddMessageRequest {
  content: string;
  role: string;
  /** #4168: per una risposta, la versione del profilo e la lingua dal completamento dello stream. */
  profileVersionId?: string | null;
  language?: string | null;
}

export interface CreateRuleSpecCommentRequest {
  atomId: string | null;
  lineNumber?: number | null;
  commentText: string;
}

export interface UpdateRuleSpecCommentRequest {
  commentText: string;
}

export interface CreateReplyRequest {
  commentText: string;
}

export type ExportFormat = 'pdf' | 'txt' | 'md';

export interface ExportChatRequest {
  format: ExportFormat;
  dateFrom?: string;
  dateTo?: string;
}

export interface BulkExportRequest {
  ruleSpecIds: string[];
}

export interface ChatClient {
  // Chat Threads
  getThreadsByGame(gameId: string): Promise<ChatThreadDto[]>;
  /** #5367 (D9): «Le tue conversazioni», i thread dell'utente col loro gioco, dal più recente. */
  getMyConversations(params?: { page?: number; pageSize?: number }): Promise<ConversationList>;
  getThreadById(threadId: string): Promise<ChatThreadDto | null>;
  createThread(request: CreateChatThreadRequest): Promise<ChatThreadDto>;
  addMessage(threadId: string, request: AddMessageRequest): Promise<ChatThreadDto>;
  closeThread(threadId: string): Promise<ChatThreadDto>;
  reopenThread(threadId: string): Promise<ChatThreadDto>;
  deleteThread(threadId: string): Promise<void>;
  updateThreadTitle(threadId: string, title: string): Promise<ChatThreadDto>;
  switchThreadAgent(threadId: string, agentType: string): Promise<ChatThreadDto>;

  // Chat Messages
  // Returns the full updated thread DTO (handler returns ChatThreadDto)
  updateMessage(chatId: string, messageId: string, content: string): Promise<ChatThreadDto>;
  /** #5231: la risposta dell'assistente dopo «Continua», intera, nello stesso messaggio. */
  replaceAssistantAnswer(threadId: string, messageId: string, content: string): Promise<void>;
  deleteMessage(chatId: string, messageId: string): Promise<void>;

  // Chat Export
  exportChat(chatId: string, request: ExportChatRequest): Promise<void>;

  // RuleSpec Comments
  getRuleSpecComments(
    gameId: string,
    version: string,
    includeResolved?: boolean
  ): Promise<RuleSpecCommentsResponse | null>;
  createRuleSpecComment(
    gameId: string,
    version: string,
    request: CreateRuleSpecCommentRequest
  ): Promise<RuleSpecComment>;
  updateRuleSpecComment(
    gameId: string,
    commentId: string,
    request: UpdateRuleSpecCommentRequest
  ): Promise<RuleSpecComment>;
  deleteRuleSpecComment(gameId: string, commentId: string): Promise<void>;
  createCommentReply(
    parentCommentId: string,
    request: CreateReplyRequest
  ): Promise<RuleSpecComment>;
  resolveComment(commentId: string): Promise<void>;
  unresolveComment(commentId: string): Promise<void>;

  // Bulk Operations
  bulkExportRuleSpecs(request: BulkExportRequest): Promise<void>;

  // Cache Management
  getCacheStats(gameId?: string): Promise<CacheStats | null>;
  invalidateGameCache(gameId: string): Promise<void>;
  invalidateCacheByTag(tag: string): Promise<void>;

  // Agent Feedback
  submitAgentFeedback(request: {
    messageId: string;
    endpoint: string;
    gameId: string;
    outcome: FeedbackOutcome;
  }): Promise<void>;
}

/**
 * Create Chat API client with Zod validation
 */
export function createChatClient({ httpClient }: CreateChatClientParams): ChatClient {
  const client: ChatClient = {
    // ========== Chat Threads ==========

    async getThreadsByGame(gameId: string): Promise<ChatThreadDto[]> {
      const response = await httpClient.get(
        `/api/v1/chat-threads?gameId=${encodeURIComponent(gameId)}`,
        ThreadsByGameResponseSchema
      );
      return response?.threads ?? [];
    },

    /**
     * Senza parametri, la pagina che il server dà da sé (la prima, 50 righe). `httpClient.get` risponde `null` solo a
     * un 401, che non è un elenco vuoto: mostrarlo come tale direbbe «nessuna conversazione» a chi ne ha.
     */
    async getMyConversations(params?: {
      page?: number;
      pageSize?: number;
    }): Promise<ConversationList> {
      const query = new URLSearchParams();
      if (params?.page !== undefined) query.set('page', String(params.page));
      if (params?.pageSize !== undefined) query.set('pageSize', String(params.pageSize));
      const search = query.toString();
      const list = await httpClient.get(
        `/api/v1/chat-threads/conversations${search ? `?${search}` : ''}`,
        ConversationListSchema
      );
      if (!list) throw new Error('Conversations unavailable (401)');
      return list;
    },

    async getThreadById(threadId: string): Promise<ChatThreadDto | null> {
      return httpClient.get(
        `/api/v1/chat-threads/${encodeURIComponent(threadId)}`,
        ChatThreadDtoSchema
      );
    },

    async createThread(request: CreateChatThreadRequest): Promise<ChatThreadDto> {
      return httpClient.post('/api/v1/chat-threads', request, ChatThreadDtoSchema);
    },

    async addMessage(threadId: string, request: AddMessageRequest): Promise<ChatThreadDto> {
      return httpClient.post(
        `/api/v1/chat-threads/${encodeURIComponent(threadId)}/messages`,
        request,
        ChatThreadDtoSchema
      );
    },

    async closeThread(threadId: string): Promise<ChatThreadDto> {
      return httpClient.post(
        `/api/v1/chat-threads/${encodeURIComponent(threadId)}/close`,
        {},
        ChatThreadDtoSchema
      );
    },

    async reopenThread(threadId: string): Promise<ChatThreadDto> {
      return httpClient.post(
        `/api/v1/chat-threads/${encodeURIComponent(threadId)}/reopen`,
        {},
        ChatThreadDtoSchema
      );
    },

    async deleteThread(threadId: string): Promise<void> {
      return httpClient.delete(`/api/v1/chat-threads/${threadId}`);
    },

    async updateThreadTitle(threadId: string, title: string): Promise<ChatThreadDto> {
      return httpClient.patch(
        `/api/v1/chat-threads/${encodeURIComponent(threadId)}`,
        { title },
        ChatThreadDtoSchema
      );
    },

    async switchThreadAgent(threadId: string, agentType: string): Promise<ChatThreadDto> {
      return httpClient.patch(
        `/api/v1/chat-threads/${encodeURIComponent(threadId)}/agent`,
        { agentType },
        ChatThreadDtoSchema
      );
    },

    // ========== Chat Messages ==========

    async updateMessage(
      chatId: string,
      messageId: string,
      content: string
    ): Promise<ChatThreadDto> {
      return httpClient.put(
        `/api/v1/chat-threads/${chatId}/messages/${messageId}`,
        { content },
        ChatThreadDtoSchema
      );
    },

    /**
     * #5231: salva la risposta dell'assistente dopo «Continua», intera, nello stesso messaggio. Non è
     * `updateMessage`, la modifica di una domanda, che rifiuta le risposte e invalida quelle dopo. Manda tutto il
     * testo, non solo il seguito: un ritentativo su 502 o 503 dà la stessa risposta, non il seguito due volte.
     */
    async replaceAssistantAnswer(
      threadId: string,
      messageId: string,
      content: string
    ): Promise<void> {
      await httpClient.put(
        `/api/v1/chat-threads/${encodeURIComponent(threadId)}/messages/${encodeURIComponent(messageId)}/answer`,
        { content }
      );
    },

    async deleteMessage(chatId: string, messageId: string): Promise<void> {
      return httpClient.delete(`/api/v1/chat-threads/${chatId}/messages/${messageId}`);
    },

    // ========== Chat Export ==========

    async exportChat(chatId: string, request: ExportChatRequest): Promise<void> {
      const baseUrl = getApiBase();
      const params = new URLSearchParams();
      if (request.format) params.append('format', request.format);
      if (request.dateFrom) params.append('dateFrom', request.dateFrom);
      if (request.dateTo) params.append('dateTo', request.dateTo);
      const query = params.toString();
      const url = `${baseUrl}/api/v1/chat-threads/${encodeURIComponent(chatId)}/export${
        query ? `?${query}` : ''
      }`;

      const response = await fetch(url, {
        method: 'GET',
        credentials: 'include',
      });
      if (!response.ok) {
        throw new Error(`Failed to export chat: ${response.status}`);
      }
      const blob = await response.blob();
      const disposition = response.headers.get('content-disposition');
      const filenameMatch = disposition?.match(/filename="?([^";]+)"?/i);
      const filename = filenameMatch?.[1] ?? `chat-${chatId}.zip`;
      downloadFile(blob, filename);
    },

    // ========== RuleSpec Comments ==========

    async getRuleSpecComments(
      gameId: string,
      version: string,
      includeResolved: boolean = true
    ): Promise<RuleSpecCommentsResponse | null> {
      const resolvedParam = includeResolved ? 'true' : 'false';
      return httpClient.get(
        `/api/v1/rulespecs/${encodeURIComponent(gameId)}/${encodeURIComponent(
          version
        )}/comments?includeResolved=${resolvedParam}`,
        RuleSpecCommentsResponseSchema
      );
    },

    async createRuleSpecComment(
      gameId: string,
      version: string,
      request: CreateRuleSpecCommentRequest
    ): Promise<RuleSpecComment> {
      return httpClient.post(
        `/api/v1/rulespecs/${encodeURIComponent(gameId)}/${encodeURIComponent(version)}/comments`,
        request,
        RuleSpecCommentSchema
      );
    },

    async updateRuleSpecComment(
      gameId: string,
      commentId: string,
      request: UpdateRuleSpecCommentRequest
    ): Promise<RuleSpecComment> {
      return httpClient.put(
        `/api/v1/comments/${encodeURIComponent(commentId)}`,
        request,
        RuleSpecCommentSchema
      );
    },

    async deleteRuleSpecComment(gameId: string, commentId: string): Promise<void> {
      return httpClient.delete(`/api/v1/comments/${encodeURIComponent(commentId)}`);
    },

    async createCommentReply(
      parentCommentId: string,
      request: CreateReplyRequest
    ): Promise<RuleSpecComment> {
      return httpClient.post(
        `/api/v1/comments/${parentCommentId}/replies`,
        request,
        RuleSpecCommentSchema
      );
    },

    async resolveComment(commentId: string): Promise<void> {
      return httpClient.post(`/api/v1/comments/${commentId}/resolve`, {});
    },

    async unresolveComment(commentId: string): Promise<void> {
      return httpClient.post(`/api/v1/comments/${commentId}/unresolve`, {});
    },

    // ========== Bulk Operations ==========

    async bulkExportRuleSpecs(request: BulkExportRequest): Promise<void> {
      const { blob, filename } = await httpClient.postFile(
        '/api/v1/rulespecs/bulk/export',
        request
      );
      downloadFile(blob, filename);
    },

    // ========== Cache Management ==========

    async getCacheStats(gameId?: string): Promise<CacheStats | null> {
      const path = gameId
        ? `/api/v1/admin/cache/stats?gameId=${encodeURIComponent(gameId)}`
        : '/api/v1/admin/cache/stats';
      return httpClient.get(path, CacheStatsSchema);
    },

    async invalidateGameCache(gameId: string): Promise<void> {
      return httpClient.delete(`/api/v1/admin/cache/games/${encodeURIComponent(gameId)}`);
    },

    async invalidateCacheByTag(tag: string): Promise<void> {
      return httpClient.delete(`/api/v1/admin/cache/tags/${encodeURIComponent(tag)}`);
    },

    // ========== Agent Feedback ==========

    async submitAgentFeedback(request: {
      messageId: string;
      endpoint: string;
      gameId: string;
      outcome: FeedbackOutcome;
    }): Promise<void> {
      return httpClient.post('/api/v1/agents/feedback', request);
    },
  };

  return client;
}

// ============================================================================
// QA Stream - SSE streaming for system agents (no agentId)
// ============================================================================

export interface QaStreamRequest {
  gameId: string;
  query: string;
  chatId?: string;
  responseStyle?: 'concise' | 'detailed';
  continuationToken?: string;
  /**
   * #5408: the references of the answer are shown below it, so the text writes no page markers. The game chat
   * sends it; without it the agent profile decides how the answer cites its pages.
   */
  referencesAttached?: boolean;
}

export const QA_EVENT_TYPES = {
  STATE_UPDATE: 0,
  CITATIONS: 1,
  COMPLETE: 4,
  TOKEN: 7,
  FOLLOW_UP: 8,
  ERROR: 5,
  /**
   * The offsets of the sentences each source backs. The server still sends it; since #4202 (D1) the
   * chat does not read it: the sources of an answer are shown only as references to a manual page
   * (`ManualReferenceButton`), never as highlighters inside its text, whose offsets did not fall on word boundaries.
   */
  INLINE_CITATION: 28,
  CONTINUATION_AVAILABLE: 29,
  /**
   * #5247: before the first token of a continuation, the unfinished last line of the answer shown so far,
   * which the model wrote again in full. The bubble drops it (only if it ends with exactly that text), then
   * appends the tokens.
   */
  CONTINUATION_REPLACE: 30,
} as const;

export interface ContinuationData {
  continuationToken: string;
  reason: string;
}

export interface ContinuationReplaceData {
  replace: string;
}

export interface QaStreamEvent {
  type: number;
  data: unknown;
}

/**
 * Async generator that streams QA responses from POST /api/v1/agents/qa/stream.
 * Yields parsed SSE events with { type, data } structure; `data` is `unknown`, and
 * `@/lib/chat/qa-stream-events` is where each event's data is read.
 *
 * StreamingEventType reference (see `QA_EVENT_TYPES`):
 *  0 = StateUpdate  (status, chatThreadId)
 *  1 = Citations    (source and page of each passage, never its text)
 *  4 = Complete     (totals and, from the chat of a game, `answerMessageId` and `references`; the answer is the
 *                    Token events, not a field)
 *  5 = Error        (errorCode, errorMessage)
 *  7 = Token        (the next piece of the answer, not the text so far: the reader appends the pieces)
 *  8 = FollowUp     (questions)
 * 29 = ContinuationAvailable (continuationToken, reason)
 *
 * The generator ends at `[DONE]`, skips an event whose JSON is malformed, and rejects with an `AbortError`
 * when `signal` is aborted.
 */
export async function* qaStream(
  request: QaStreamRequest,
  signal?: AbortSignal
): AsyncGenerator<QaStreamEvent> {
  const baseUrl = getApiBase();
  const response = await fetch(`${baseUrl}/api/v1/agents/qa/stream`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(request),
    credentials: 'include',
    signal,
  });

  // #4388: due risposte aperte per utente; la terza riceve 429 e la vista lo dice.
  throwIfQaTooManyRequests(response);
  if (!response.ok) {
    throw new Error(`QA stream failed: HTTP ${response.status}`);
  }

  const reader = response.body?.getReader();
  if (!reader) throw new Error('No response body');

  const decoder = new TextDecoder();
  let buffer = '';

  try {
    while (true) {
      const { done, value } = await reader.read();
      if (done) break;

      buffer += decoder.decode(value, { stream: true });

      const parts = buffer.split('\n\n');
      buffer = parts.pop() || '';

      for (const part of parts) {
        if (!part.trim()) continue;

        const lines = part.split('\n');
        const dataLines = lines
          .filter((l: string) => l.startsWith('data:'))
          .map((l: string) => l.slice(5).trim());
        if (!dataLines.length) continue;
        const raw = dataLines.join('\n');
        if (raw === '[DONE]') return;

        try {
          const event = JSON.parse(raw) as { type: number; data: unknown; timestamp?: string };
          yield { type: event.type, data: event.data };
        } catch {
          // Skip malformed JSON
          continue;
        }
      }
    }
  } finally {
    reader.releaseLock();
  }
}
