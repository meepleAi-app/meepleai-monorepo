import { create } from 'zustand';
import { persist } from 'zustand/middleware';

import type {
  AgentConfigSnapshot,
  ApiTrace,
  CacheInfo,
  CompletionMetadata,
  CostBreakdown,
  CostEstimate,
  DataFlowStep,
  LatencyBreakdown,
  LogEntry,
  PipelineStepTiming,
  PromptTemplateInfo,
  Snippet,
  StrategyInfo,
  TierInfo,
  TomacLayer,
} from '@/lib/agent/playground-sse-parser';

export type PlaygroundStrategy = 'RetrievalOnly' | 'SingleModel' | 'MultiModelConsensus';

export interface Message {
  id: string;
  role: 'user' | 'assistant' | 'system';
  content: string;
  timestamp: Date;
  metadata?: {
    tokens?: number;
    latency?: number;
    model?: string;
  };
  feedback?: 'up' | 'down' | null;
}

export interface PipelineStep {
  message: string;
  timestamp: number;
}

export interface PlaygroundState {
  // Core chat state
  messages: Message[];
  sessionId: string | null;
  isStreaming: boolean;
  currentAgentId: string | null;

  // Strategy selection
  strategy: PlaygroundStrategy;

  // Model override, and the provider that filters the list of models
  modelOverride: string | null;
  providerFilter: string | null;

  // SSE-derived state (per response cycle)
  citations: Snippet[];
  stateUpdates: string[];
  pipelineSteps: PipelineStep[];
  followUpQuestions: string[];
  tokenBreakdown: { prompt: number; completion: number; total: number } | null;
  confidence: number | null;
  latencyMs: number | null;
  agentConfig: AgentConfigSnapshot | null;
  latencyBreakdown: LatencyBreakdown | null;
  costBreakdown: CostBreakdown | null;
  sessionTotalCost: number;
  activeStrategy: string | null;
  strategyInfo: StrategyInfo | null;
  pipelineTimings: PipelineStepTiming[];

  // Cache observability (Issue #4443)
  cacheInfo: CacheInfo | null;
  sessionCacheHits: number;
  sessionCacheRequests: number;

  // API call tracing (Issue #4444)
  apiTraces: ApiTrace[];

  // Developer console log entries (Issue #4445)
  logEntries: LogEntry[];

  // TOMAC-RAG layer visualization (Issue #4446)
  tomacLayers: TomacLayer[];

  // Resolved system prompt from backend (Issue #4468)
  resolvedSystemPrompt: string | null;

  // Prompt template info (Issue #4469)
  promptTemplateInfo: PromptTemplateInfo | null;

  // Tier info (Issue #4471)
  tierInfo: TierInfo | null;

  // Cost estimate (Issue #4472)
  costEstimate: CostEstimate | null;

  // Data flow (Issue #4456)
  dataFlowSteps: DataFlowStep[];

  // System message
  systemMessage: string;

  // Game context for RAG
  currentGameId: string | null;

  // Actions - Core
  addMessage: (message: Omit<Message, 'id' | 'timestamp'>) => void;
  appendToLastMessage: (content: string) => void;
  updateMessageMetadata: (messageId: string, metadata: Message['metadata']) => void;
  setMessageFeedback: (messageId: string, feedback: 'up' | 'down' | null) => void;
  clearMessages: () => void;
  setStreaming: (isStreaming: boolean) => void;
  setCurrentAgent: (agentId: string | null) => void;
  startSession: () => void;
  endSession: () => void;

  // Actions - Strategy
  setStrategy: (strategy: PlaygroundStrategy) => void;

  // Actions - Model override
  setModelOverride: (model: string | null) => void;
  /**
   * #5460: the provider only filters the list of models. With none, the model goes too, and the agent's own model
   * answers; with one, a model it does not list goes.
   */
  chooseProviderFilter: (provider: string | null, modelsOfProvider: readonly string[]) => void;
  resetOverrides: () => void;

  // Actions - SSE state
  addCitations: (citations: Snippet[]) => void;
  addStateUpdate: (message: string) => void;
  setFollowUpQuestions: (questions: string[]) => void;
  setCompletionMetadata: (metadata: CompletionMetadata) => void;
  setLatencyMs: (latencyMs: number) => void;
  clearResponseState: () => void;

  // Actions - System message
  setSystemMessage: (message: string) => void;

  // Actions - Game context
  setCurrentGameId: (gameId: string | null) => void;
}

export const usePlaygroundStore = create<PlaygroundState>()(
  persist(
    set => ({
      // Core state
      messages: [],
      sessionId: null,
      isStreaming: false,
      currentAgentId: null,

      // Strategy
      strategy: 'SingleModel' as PlaygroundStrategy,

      // Model override, and the provider that filters the list of models
      modelOverride: null,
      providerFilter: null,

      // SSE-derived state
      citations: [],
      stateUpdates: [],
      pipelineSteps: [],
      followUpQuestions: [],
      tokenBreakdown: null,
      confidence: null,
      latencyMs: null,
      agentConfig: null,
      latencyBreakdown: null,
      costBreakdown: null,
      sessionTotalCost: 0,
      activeStrategy: null,
      strategyInfo: null,
      pipelineTimings: [],

      // Cache observability
      cacheInfo: null,
      sessionCacheHits: 0,
      sessionCacheRequests: 0,

      // API call tracing
      apiTraces: [],

      // Developer console
      logEntries: [],

      // TOMAC layers
      tomacLayers: [],

      // Resolved system prompt
      resolvedSystemPrompt: null,

      // Prompt template info
      promptTemplateInfo: null,

      // Tier info
      tierInfo: null,

      // Cost estimate
      costEstimate: null,

      // Data flow
      dataFlowSteps: [],

      // System message
      systemMessage: '',

      // Game context
      currentGameId: null,

      // ─── Core Actions ────────────────────────────

      addMessage: message =>
        set(state => ({
          messages: [
            ...state.messages,
            {
              ...message,
              id: crypto.randomUUID(),
              timestamp: new Date(),
            },
          ],
        })),

      appendToLastMessage: content =>
        set(state => {
          const messages = [...state.messages];
          const lastMessage = messages[messages.length - 1];
          if (lastMessage && lastMessage.role === 'assistant') {
            lastMessage.content += content;
          }
          return { messages };
        }),

      updateMessageMetadata: (messageId, metadata) =>
        set(state => ({
          messages: state.messages.map(msg =>
            msg.id === messageId ? { ...msg, metadata: { ...msg.metadata, ...metadata } } : msg
          ),
        })),

      setMessageFeedback: (messageId, feedback) =>
        set(state => ({
          messages: state.messages.map(msg => (msg.id === messageId ? { ...msg, feedback } : msg)),
        })),

      clearMessages: () =>
        set({
          messages: [],
          sessionId: null,
          citations: [],
          stateUpdates: [],
          pipelineSteps: [],
          followUpQuestions: [],
          tokenBreakdown: null,
          confidence: null,
          latencyMs: null,
          agentConfig: null,
          latencyBreakdown: null,
          costBreakdown: null,
          sessionTotalCost: 0,
          activeStrategy: null,
          strategyInfo: null,
          pipelineTimings: [],
          cacheInfo: null,
          sessionCacheHits: 0,
          sessionCacheRequests: 0,
          apiTraces: [],
          logEntries: [],
          tomacLayers: [],
          resolvedSystemPrompt: null,
          promptTemplateInfo: null,
          tierInfo: null,
          costEstimate: null,
          dataFlowSteps: [],
        }),

      setStreaming: isStreaming => set({ isStreaming }),

      setCurrentAgent: agentId => set({ currentAgentId: agentId }),

      startSession: () =>
        set({
          sessionId: crypto.randomUUID(),
          messages: [],
          isStreaming: false,
          citations: [],
          stateUpdates: [],
          pipelineSteps: [],
          followUpQuestions: [],
          tokenBreakdown: null,
          confidence: null,
          latencyMs: null,
          agentConfig: null,
          latencyBreakdown: null,
          costBreakdown: null,
          sessionTotalCost: 0,
          activeStrategy: null,
          strategyInfo: null,
          pipelineTimings: [],
          cacheInfo: null,
          sessionCacheHits: 0,
          sessionCacheRequests: 0,
          apiTraces: [],
          logEntries: [],
          tomacLayers: [],
          resolvedSystemPrompt: null,
          promptTemplateInfo: null,
          tierInfo: null,
          costEstimate: null,
          dataFlowSteps: [],
        }),

      endSession: () =>
        set({
          sessionId: null,
          isStreaming: false,
        }),

      // ─── Strategy Actions ──────────────────────────

      setStrategy: strategy => set({ strategy }),

      // ─── Model Override Actions ────────────────────

      setModelOverride: model => set({ modelOverride: model }),
      chooseProviderFilter: (provider, modelsOfProvider) =>
        set(state => ({
          providerFilter: provider,
          modelOverride:
            provider !== null &&
            state.modelOverride !== null &&
            modelsOfProvider.includes(state.modelOverride)
              ? state.modelOverride
              : null,
        })),
      resetOverrides: () => set({ modelOverride: null, providerFilter: null }),

      // ─── SSE State Actions ───────────────────────

      addCitations: citations =>
        set(state => ({
          citations: [...state.citations, ...citations],
        })),

      addStateUpdate: message =>
        set(state => ({
          stateUpdates: [...state.stateUpdates, message],
          pipelineSteps: [...state.pipelineSteps, { message, timestamp: Date.now() }],
        })),

      setFollowUpQuestions: questions => set({ followUpQuestions: questions }),

      setCompletionMetadata: metadata =>
        set(state => {
          const ci = metadata.cacheInfo ?? null;
          const isRequest = ci && ci.status !== 'skip';
          const isHit = ci?.status === 'hit';
          return {
            tokenBreakdown: {
              prompt: metadata.promptTokens,
              completion: metadata.completionTokens,
              total: metadata.totalTokens,
            },
            confidence: metadata.confidence ?? null,
            agentConfig: metadata.agentConfig ?? null,
            latencyBreakdown: metadata.latencyBreakdown ?? null,
            costBreakdown: metadata.costBreakdown ?? null,
            sessionTotalCost: state.sessionTotalCost + (metadata.costBreakdown?.totalCost ?? 0),
            activeStrategy: metadata.strategy ?? null,
            strategyInfo: metadata.strategyInfo ?? null,
            pipelineTimings: metadata.pipelineTimings ?? [],
            cacheInfo: ci,
            sessionCacheRequests: state.sessionCacheRequests + (isRequest ? 1 : 0),
            sessionCacheHits: state.sessionCacheHits + (isHit ? 1 : 0),
            apiTraces: metadata.apiTraces ?? [],
            logEntries: metadata.logEntries ?? [],
            tomacLayers: metadata.tomacLayers ?? [],
            resolvedSystemPrompt: metadata.systemPrompt ?? null,
            promptTemplateInfo: metadata.promptTemplateInfo ?? null,
            tierInfo: metadata.tierInfo ?? null,
            costEstimate: metadata.costEstimate ?? null,
            dataFlowSteps: metadata.dataFlowSteps ?? [],
          };
        }),

      setLatencyMs: latencyMs => set({ latencyMs }),

      clearResponseState: () =>
        set({
          citations: [],
          stateUpdates: [],
          pipelineSteps: [],
          followUpQuestions: [],
          tokenBreakdown: null,
          confidence: null,
          latencyMs: null,
          agentConfig: null,
          latencyBreakdown: null,
          costBreakdown: null,
          activeStrategy: null,
          strategyInfo: null,
          pipelineTimings: [],
          cacheInfo: null,
          apiTraces: [],
          logEntries: [],
          tomacLayers: [],
          resolvedSystemPrompt: null,
          promptTemplateInfo: null,
          tierInfo: null,
          costEstimate: null,
          dataFlowSteps: [],
        }),

      // ─── System Message ──────────────────────────

      setSystemMessage: message => set({ systemMessage: message }),

      // ─── Game Context ─────────────────────────────

      setCurrentGameId: gameId => set({ currentGameId: gameId }),
    }),
    {
      name: 'playground-storage',
      // #5423: the system message is not saved. It was, and the API ignored it; once the API reads it, a value left
      // in the browser by an old scenario run would reach the model, for any agent. Version 1 drops the one saved
      // before: leaving it out of partialize alone is not enough, since rehydration merges what was saved.
      version: 1,
      migrate: (persisted, version) => {
        if (
          version < 1 &&
          persisted &&
          typeof persisted === 'object' &&
          'systemMessage' in persisted
        ) {
          const { systemMessage: _dropped, ...rest } = persisted as Record<string, unknown>;
          return rest;
        }
        return persisted;
      },
      partialize: state => ({
        messages: state.messages,
        currentAgentId: state.currentAgentId,
        currentGameId: state.currentGameId,
        strategy: state.strategy,
      }),
    }
  )
);
