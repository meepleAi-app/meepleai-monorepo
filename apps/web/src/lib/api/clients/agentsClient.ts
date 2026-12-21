/**
 * Agents Client (Issue #868)
 *
 * Modular client for KnowledgeBase Agent operations.
 * Covers: agent listing, typologies, player-mode suggestions.
 */

import { z } from 'zod';

import {
  AgentDtoSchema,
  GetAllAgentsResponseSchema,
  PlayerModeSuggestionResponseSchema,
  typologySchema, // Issue #4126
  type AgentDto,
  type PlayerModeSuggestionRequest,
  type PlayerModeSuggestionResponse,
  type Typology, // Added for AGT-012
} from '../schemas';

import type { HttpClient } from '../core/httpClient';

export interface CreateAgentsClientParams {
  httpClient: HttpClient;
}

/**
 * Agents API client with Zod validation
 */
export function createAgentsClient({ httpClient }: CreateAgentsClientParams) {
  return {
    // ========== Agent Queries ==========

    /**
     * Get all agents with optional filtering
     * Implements GetAllAgentsQuery from backend
     * @param activeOnly If true, only return active agents
     * @param type Optional agent type filter
     * @param scope Optional scope: `'my-library'` returns agents whose game is in
     *   the caller's library + system agents (BE-2 #1589). Omit for global list.
     * Resolved by Wave B.2 hotfix #641 (2026-05-03) — route registered in AgentsEndpoints.cs.
     */
    async getAll(activeOnly?: boolean, type?: string, scope?: 'my-library'): Promise<AgentDto[]> {
      const params = new URLSearchParams();
      if (activeOnly !== undefined) {
        params.append('activeOnly', activeOnly.toString());
      }
      if (type) {
        params.append('type', type);
      }
      if (scope) {
        params.append('scope', scope);
      }

      const url = `/api/v1/agents${params.toString() ? `?${params.toString()}` : ''}`;
      const response = await httpClient.get<{
        success: boolean;
        agents: AgentDto[];
        count: number;
      }>(url, GetAllAgentsResponseSchema);

      return response?.agents ?? [];
    },

    /**
     * Get available agents (active only, convenience method)
     */
    async getAvailable(type?: string): Promise<AgentDto[]> {
      return this.getAll(true, type);
    },

    /**
     * Get agent by ID
     * Implements GetAgentByIdQuery from backend
     * @param id Agent ID (GUID format)
     * Resolved by #647 (2026-05-04) — route registered in AgentsEndpoints.cs.
     */
    async getById(id: string): Promise<AgentDto | null> {
      return httpClient.get(`/api/v1/agents/${encodeURIComponent(id)}`, AgentDtoSchema);
    },

    /**
     * Get approved agent typologies (authenticated endpoint)
     * Issue #3186 (AGT-012): Agent Config Modal
     * @param status Filter by status (default: 'Approved')
     * Resolved by #649 (2026-05-04) — route registered in AgentTypologiesEndpoints.cs.
     */
    async getTypologies(status: 'Approved' = 'Approved'): Promise<Typology[]> {
      const params = new URLSearchParams();
      params.append('status', status);

      const url = `/api/v1/agent-typologies?${params.toString()}`;
      const response = await httpClient.get<{
        success: boolean;
        typologies: Typology[];
        total: number;
      }>(
        url,
        z.object({
          success: z.boolean(),
          typologies: z.array(typologySchema),
          total: z.number(),
        })
      );

      return response?.typologies ?? [];
    },

    /**
     * Get recent agents for dashboard widget
     * Issue #4126: API Integration
     * Resolved by #650 (2026-05-04) — route registered in AgentsEndpoints.cs.
     */
    async getRecent(limit: number = 10): Promise<AgentDto[]> {
      const response = await httpClient.get<AgentDto[]>(
        `/api/v1/agents/recent?limit=${limit}`,
        z.array(AgentDtoSchema)
      );
      return response ?? [];
    },

    // ========== Agent Commands ==========

    // #3954: `invoke`, `create`, `configure` and `invokeChess` stood here. They posted to
    // /agents/{id}/invoke, /agents, /agents/{id}/configure and /agents/chess, routes the backend
    // does not mount, and nothing called them.

    /**
     * Suggest player move (convenience wrapper)
     * POST /api/v1/agents/player-mode/suggest
     *
     * Issue #2421: Player Mode UI Controls
     */
    async suggestPlayerMove(
      request: PlayerModeSuggestionRequest
    ): Promise<PlayerModeSuggestionResponse> {
      const response = await httpClient.post(
        '/api/v1/agents/player-mode/suggest',
        request,
        PlayerModeSuggestionResponseSchema
      );
      if (!response) {
        throw new Error('Failed to suggest player move: no response from server');
      }
      return response;
    },

    // ========== Agent Chat SSE (Issue #4126) ==========

    // Issue #4139: the `chat()` generator that stood here posted to
    // POST /api/v1/agents/{agentId}/chat, a route the backend never mounted, and
    // had no consumer left once `useAgentChatStream` moved to /agents/qa/stream.
    // Removed rather than marked: there is nothing to keep it for.
    //
    // #3954: so were `getDocuments`/`updateDocuments` (/agents/{id}/documents), `submitFeedback`
    // (/ai/agents/feedback), `testTypology` (/agent-typologies/{id}/test) and `estimateAgentCost`
    // (/admin/agents/estimate-cost): no route on the backend, no caller here.
  };
}

export type AgentsClient = ReturnType<typeof createAgentsClient>;
