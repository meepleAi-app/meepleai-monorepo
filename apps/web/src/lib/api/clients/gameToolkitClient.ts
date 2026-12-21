/**
 * GameToolkit API Client
 *
 * AI-assisted toolkit generation endpoints (Phase 0).
 *
 * Endpoints:
 * - POST /api/v1/game-toolkits/{gameId}/generate-from-kb  — AI suggestion from KB
 * - POST /api/v1/game-toolkits/{gameId}/apply-ai-suggestion — Apply AI suggestion
 * - GET  /api/v1/game-toolkits/by-game/{gameId} e /by-private-game/{id} — il punteggio dei toolkit di un gioco (#5315)
 */

import { z } from 'zod';

import {
  AiToolkitSuggestionSchema,
  GameToolkitTemplateDtoSchema,
  ToolkitScoringDtoSchema,
  type AiToolkitSuggestion,
  type GameToolkitTemplateDto,
  type ToolkitScoringDto,
} from '../schemas/toolkit.schemas';

import type { GameToolkitDto } from '../../types/gameToolkit';
import type { HttpClient } from '../core/httpClient';

export interface GameToolkitClient {
  /**
   * Generate an AI toolkit suggestion from knowledge-base content.
   *
   * @param gameId - SharedGame UUID
   * @returns AI-generated toolkit suggestion with reasoning
   */
  generateToolkitFromKb(gameId: string): Promise<AiToolkitSuggestion>;

  /**
   * Apply an AI suggestion to create or update a toolkit.
   *
   * @param gameId     - SharedGame UUID
   * @param toolkitId  - Existing toolkit UUID to update, or null to create new
   * @param suggestion - The AI suggestion payload
   * @returns The created/updated GameToolkitDto
   */
  applyAiSuggestion(
    gameId: string,
    toolkitId: string | null,
    suggestion: AiToolkitSuggestion
  ): Promise<GameToolkitDto>;

  // Template marketplace
  getApprovedTemplates(category?: string): Promise<GameToolkitTemplateDto[]>;
  getPendingReviewTemplates(): Promise<GameToolkitTemplateDto[]>;
  submitForReview(toolkitId: string): Promise<GameToolkitTemplateDto>;
  approveTemplate(toolkitId: string, notes?: string): Promise<GameToolkitTemplateDto>;
  rejectTemplate(toolkitId: string, notes: string): Promise<GameToolkitTemplateDto>;
  cloneFromTemplate(templateId: string, gameId: string): Promise<GameToolkitDto>;

  /**
   * #5315: i toolkit di un gioco del catalogo (`GET /game-toolkits/by-game/{id}`, dal più recente), ridotti a ciò che
   * serve al punteggio di default di una partita: la pubblicazione e il modello di punteggio.
   */
  getToolkitScoringByGame(gameId: string): Promise<ToolkitScoringDto[]>;

  /** #5315: lo stesso per un gioco privato dell'utente (`GET /game-toolkits/by-private-game/{id}`). */
  getToolkitScoringByPrivateGame(privateGameId: string): Promise<ToolkitScoringDto[]>;
}

export function createGameToolkitClient({
  httpClient,
}: {
  httpClient: HttpClient;
}): GameToolkitClient {
  return {
    async generateToolkitFromKb(gameId) {
      const response = await httpClient.post<AiToolkitSuggestion>(
        `/api/v1/game-toolkits/${gameId}/generate-from-kb`,
        {}
      );
      return AiToolkitSuggestionSchema.parse(response);
    },

    async applyAiSuggestion(gameId, toolkitId, suggestion) {
      const response = await httpClient.post<GameToolkitDto>(
        `/api/v1/game-toolkits/${gameId}/apply-ai-suggestion`,
        { toolkitId, suggestion }
      );
      return response;
    },

    // Template marketplace
    async getApprovedTemplates(category) {
      const params = category ? `?category=${encodeURIComponent(category)}` : '';
      const response = await httpClient.get<GameToolkitTemplateDto[]>(
        `/api/v1/game-toolkits/templates${params}`
      );
      return (response ?? []).map(t => GameToolkitTemplateDtoSchema.parse(t));
    },

    async getPendingReviewTemplates() {
      const response = await httpClient.get<GameToolkitTemplateDto[]>(
        `/api/v1/game-toolkits/templates/pending-review`
      );
      return (response ?? []).map(t => GameToolkitTemplateDtoSchema.parse(t));
    },

    async submitForReview(toolkitId) {
      const response = await httpClient.post<GameToolkitTemplateDto>(
        `/api/v1/game-toolkits/${toolkitId}/submit-for-review`,
        {}
      );
      return GameToolkitTemplateDtoSchema.parse(response);
    },

    async approveTemplate(toolkitId, notes) {
      const response = await httpClient.post<GameToolkitTemplateDto>(
        `/api/v1/game-toolkits/${toolkitId}/approve`,
        { notes: notes ?? null }
      );
      return GameToolkitTemplateDtoSchema.parse(response);
    },

    async rejectTemplate(toolkitId, notes) {
      const response = await httpClient.post<GameToolkitTemplateDto>(
        `/api/v1/game-toolkits/${toolkitId}/reject`,
        { notes }
      );
      return GameToolkitTemplateDtoSchema.parse(response);
    },

    async getToolkitScoringByGame(gameId) {
      const response = await httpClient.get(
        `/api/v1/game-toolkits/by-game/${encodeURIComponent(gameId)}`,
        z.array(ToolkitScoringDtoSchema)
      );
      // The client answers null only on a 401: no toolkit, hence the default scoring.
      return response ?? [];
    },

    async getToolkitScoringByPrivateGame(privateGameId) {
      // Another user's private game answers an empty list (the server joins on the owner), not a 404.
      const response = await httpClient.get(
        `/api/v1/game-toolkits/by-private-game/${encodeURIComponent(privateGameId)}`,
        z.array(ToolkitScoringDtoSchema)
      );
      return response ?? [];
    },

    async cloneFromTemplate(templateId, gameId) {
      const response = await httpClient.post<GameToolkitDto>(
        `/api/v1/game-toolkits/clone-from-template/${templateId}`,
        { gameId }
      );
      return response;
    },
  };
}
