'use client';

import { useEffect, useState } from 'react';

import { useQuery } from '@tanstack/react-query';
import { ChevronDown, Download, RotateCcw, Trash2 } from 'lucide-react';
import { toast } from 'sonner';

import {
  buildChatBody,
  chatSettingsOf,
  chosenSystemMessage,
  SYSTEM_MESSAGE_MAX,
  systemMessageProblem,
} from '@/components/playground/chat-body';
import type { SystemMessageChoice } from '@/components/playground/chat-body';
import { ChatInterface } from '@/components/playground/ChatInterface';
import { ComparisonView } from '@/components/playground/ComparisonView';
import { DebugPanel } from '@/components/playground/DebugPanel';
import {
  FALLBACK_PROVIDER_MODELS,
  routableModelGroups,
} from '@/components/playground/model-override';
import { chatFailure } from '@/components/playground/playground-errors';
import { RagContextViewer } from '@/components/playground/RagContextViewer';
import { runMessages } from '@/components/playground/scenario-form';
import { ScenarioManager } from '@/components/playground/ScenarioManager';
import {
  Button,
  Label,
  RadioGroup,
  RadioGroupItem,
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
  Tabs,
  TabsContent,
  TabsList,
  TabsTrigger,
  Textarea,
} from '@/components/ui';
import { useAdminConfig, parseConfigValue } from '@/hooks/useAdminConfig';
import { parsePlaygroundSSEChunk } from '@/lib/agent/playground-sse-parser';
import type { PlaygroundSSEHandlers } from '@/lib/agent/playground-sse-parser';
import { agentDefinitionsApi } from '@/lib/api/agent-definitions.api';
import { useApiClient } from '@/lib/api/context';
import type { PlaygroundTestScenarioDto } from '@/lib/api/schemas/playground-scenarios.schemas';
import { usePlaygroundStore } from '@/stores/playground-store';
import type { PlaygroundStrategy } from '@/stores/playground-store';

// Fallback constants used when the API is unreachable
const FALLBACK_STRATEGY_OPTIONS: {
  value: PlaygroundStrategy;
  label: string;
  description: string;
}[] = [
  {
    value: 'SingleModel',
    label: 'SingleModel (POC)',
    description: 'RAG + single LLM call via configured provider. Default for all agents.',
  },
  {
    value: 'RetrievalOnly',
    label: 'RetrievalOnly',
    description: 'Return RAG chunks only, no LLM call. Zero cost.',
  },
  {
    value: 'MultiModelConsensus',
    label: 'MultiModelConsensus',
    description: 'RAG + dual-model (GPT-4 + Claude) consensus response.',
  },
];

export default function AgentPlaygroundPage() {
  const [selectedAgentId, setSelectedAgentId] = useState<string>('');
  const [showAdvanced, setShowAdvanced] = useState(false);
  const {
    clearMessages,
    setCurrentAgent,
    addMessage,
    appendToLastMessage,
    updateMessageMetadata,
    setStreaming,
    addCitations,
    addStateUpdate,
    setFollowUpQuestions,
    setCompletionMetadata,
    setLatencyMs,
    clearResponseState,
    systemMessage,
    setSystemMessage,
    currentGameId,
    setCurrentGameId,
    strategy,
    setStrategy,
    modelOverride,
    setModelOverride,
    providerFilter,
    chooseProviderFilter,
    resetOverrides,
  } = usePlaygroundStore();

  // #5423: the override replaces the prompt of the agent it was written for, and the page forgets which agent that was
  // when it unmounts, while the store lives on across client-side navigation. So the override goes with the page.
  useEffect(() => () => usePlaygroundStore.getState().setSystemMessage(''), []);

  // The chat checks this before it clears its field and shows the message, so a refused send loses nothing.
  const sendBlockedReason = systemMessageProblem(chosenSystemMessage(systemMessage, undefined));

  const apiClient = useApiClient();

  // Dynamic config from API, falling back to hardcoded defaults
  const { data: modelsConfig } = useAdminConfig('models');
  const { data: strategiesConfig } = useAdminConfig('strategies');

  // #5460: only the models a client serves, from the configuration's list or the fallback; the provider filters them.
  const PROVIDER_MODELS = routableModelGroups(
    parseConfigValue<unknown>(modelsConfig, 'provider_models') ?? FALLBACK_PROVIDER_MODELS
  );

  const STRATEGY_OPTIONS =
    parseConfigValue<{ value: PlaygroundStrategy; label: string; description: string }[]>(
      strategiesConfig,
      'strategy_options'
    ) ?? FALLBACK_STRATEGY_OPTIONS;

  const { data: agents = [] } = useQuery({
    queryKey: ['admin', 'agent-definitions', { activeOnly: true }],
    queryFn: () => agentDefinitionsApi.getAll({ activeOnly: true }),
  });

  const { data: gamesResult } = useQuery({
    queryKey: ['shared-games', { pageSize: 100 }],
    queryFn: () => apiClient.sharedGames.search({ pageSize: 100 }),
  });

  const games = gamesResult?.items ?? [];

  // Note: Currently no games have RAG documents in DB (all show as "No RAG")
  // TODO: Add backend filter or document count field to show only RAG-ready games
  // For now, show all games with visual indicator

  /**
   * #5423: `systemMessageChoice` is the system message to send — `undefined` takes the panel's, `null` sends none. The
   * settings are read from the store when the message leaves, not from this render: a run used to set the panel and
   * send from the same closure, so it sent the previous render's value.
   */
  const handleSendMessage = async (message: string, systemMessageChoice?: SystemMessageChoice) => {
    if (!selectedAgentId) {
      toast.error('Please select an agent first');
      return;
    }

    const settings = chatSettingsOf(usePlaygroundStore.getState());
    const problem = systemMessageProblem(
      chosenSystemMessage(settings.systemMessage, systemMessageChoice)
    );
    if (problem) {
      toast.error(problem);
      return;
    }

    // Reset per-response state before new request
    clearResponseState();
    setStreaming(true);

    const requestStartTime = Date.now();

    try {
      const response = await fetch(
        `/api/v1/admin/agent-definitions/${selectedAgentId}/playground/chat`,
        {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(buildChatBody(message, settings, systemMessageChoice)),
        }
      );

      if (!response.ok) {
        // #5387: a refused message (empty, over 4000 characters) is a 422 that says why.
        throw await chatFailure(response);
      }

      const reader = response.body?.getReader();
      const decoder = new TextDecoder();

      // Add placeholder assistant message for streaming tokens
      addMessage({ role: 'assistant', content: '' });

      const handlers: PlaygroundSSEHandlers = {
        onToken: token => appendToLastMessage(token),
        onStateUpdate: msg => addStateUpdate(msg),
        onCitations: citations => addCitations(citations),
        onFollowUpQuestions: questions => setFollowUpQuestions(questions),
        onComplete: metadata => {
          setCompletionMetadata(metadata);
          setLatencyMs(Date.now() - requestStartTime);
          const lastMsg = usePlaygroundStore.getState().messages.slice(-1)[0];
          if (lastMsg) {
            updateMessageMetadata(lastMsg.id, {
              tokens: metadata.totalTokens,
              latency: Date.now() - requestStartTime,
            });
          }
        },
        onError: error => {
          toast.error(error.errorMessage || 'Stream error');
        },
        onHeartbeat: () => {
          // Keep-alive, no action needed
        },
      };

      while (reader) {
        const { done, value } = await reader.read();
        if (done) break;

        const chunk = decoder.decode(value, { stream: true });
        parsePlaygroundSSEChunk(chunk, handlers);
      }
    } catch (error) {
      toast.error(
        `Failed to send message: ${error instanceof Error ? error.message : 'Unknown error'}`
      );
    } finally {
      setStreaming(false);
    }
  };

  const handleRunScenario = async (scenario: PlaygroundTestScenarioDto) => {
    // #5387: a scenario holds a list of messages; the run takes its first user and system message.
    const { userMessage, systemMessage: scenarioSystemMessage } = runMessages(scenario);

    // #5423: the run sends the scenario's own system message, or none (the agent's prompt): never the panel's, which
    // it leaves as it was. So a scenario answers the same whatever the panel holds.
    addMessage({ role: 'user', content: userMessage });
    await handleSendMessage(userMessage, scenarioSystemMessage);
  };

  const handleClearChat = () => {
    clearMessages();
    toast.success('Chat cleared');
  };

  const handleExportJson = () => {
    const { messages } = usePlaygroundStore.getState();
    const json = JSON.stringify(messages, null, 2);
    const blob = new Blob([json], { type: 'application/json' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `playground-${Date.now()}.json`;
    a.click();
    URL.revokeObjectURL(url);
    toast.success('Conversation exported as JSON');
  };

  const handleExportMarkdown = () => {
    const { messages } = usePlaygroundStore.getState();
    const md = messages.map(msg => `**${msg.role}**: ${msg.content}`).join('\n\n');
    const blob = new Blob([md], { type: 'text/markdown' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `playground-${Date.now()}.md`;
    a.click();
    URL.revokeObjectURL(url);
    toast.success('Conversation exported as Markdown');
  };

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <div>
          <h1 className="text-3xl font-bold">Agent Playground</h1>
          <p className="text-muted-foreground">Test and debug AI agents in real-time</p>
        </div>

        <div className="flex gap-2">
          <Button variant="outline" onClick={handleExportJson}>
            <Download className="h-4 w-4 mr-2" />
            Export JSON
          </Button>
          <Button variant="outline" onClick={handleExportMarkdown}>
            <Download className="h-4 w-4 mr-2" />
            Export MD
          </Button>
          <Button variant="destructive" onClick={handleClearChat}>
            <Trash2 className="h-4 w-4 mr-2" />
            Clear
          </Button>
        </div>
      </div>

      {/* Agent & Game Selectors */}
      <div className="flex gap-4 items-end">
        <div className="flex-1">
          <label className="text-sm font-medium mb-2 block">
            Select Agent
            {selectedAgentId && (
              <span className="ml-2 text-xs text-muted-foreground">
                ({agents.find(a => a.id === selectedAgentId)?.description || 'Selected'})
              </span>
            )}
          </label>
          <Select
            value={selectedAgentId}
            onValueChange={value => {
              // #5423: the system message replaces this agent's prompt; it does not carry to another agent.
              if (selectedAgentId && value !== selectedAgentId) setSystemMessage('');
              setSelectedAgentId(value);
              setCurrentAgent(value);
            }}
          >
            <SelectTrigger>
              <SelectValue placeholder="Choose an agent to test..." />
            </SelectTrigger>
            <SelectContent>
              {agents.map(agent => (
                <SelectItem key={agent.id} value={agent.id}>
                  {agent.name}
                  <span className="text-xs text-muted-foreground ml-2">({agent.config.model})</span>
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>

        <div className="flex-1">
          <label className="text-sm font-medium mb-2 block">
            Game Context (RAG)
            {currentGameId && (
              <span className="ml-2 inline-flex items-center px-2 py-0.5 rounded text-xs font-medium bg-blue-100 text-blue-800">
                Active: {games.find(g => g.id === currentGameId)?.title}
              </span>
            )}
          </label>
          <Select
            value={currentGameId ?? '__none__'}
            onValueChange={value => setCurrentGameId(value === '__none__' ? null : value)}
          >
            <SelectTrigger>
              <SelectValue placeholder="No game (pure LLM)" />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value="__none__">
                <span className="font-medium">No game</span>
                <span className="text-xs text-muted-foreground ml-2">(pure LLM, no RAG)</span>
              </SelectItem>
              {games.length === 0 && (
                <div className="px-2 py-6 text-center text-sm text-muted-foreground">
                  No games available. Upload rulebooks in Admin → Shared Games.
                </div>
              )}
              {games.map(game => (
                <SelectItem key={game.id} value={game.id}>
                  <div className="flex items-center justify-between w-full gap-2">
                    <div className="flex flex-col flex-1 min-w-0">
                      <span className="font-medium truncate">{game.title}</span>
                      <span className="text-xs text-muted-foreground">
                        {game.yearPublished} • {game.minPlayers}-{game.maxPlayers} players
                      </span>
                    </div>
                    {/* TODO: Replace with actual hasDocuments check when backend provides it */}
                    <span className="text-xs px-1.5 py-0.5 rounded bg-amber-100 text-amber-800 shrink-0">
                      No RAG
                    </span>
                  </div>
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>
      </div>

      {/* Strategy Selector */}
      <div>
        <label className="text-sm font-medium mb-3 block">Execution Strategy</label>
        <RadioGroup
          value={strategy}
          onValueChange={value => setStrategy(value as PlaygroundStrategy)}
          className="flex gap-4"
        >
          {STRATEGY_OPTIONS.map(option => (
            <div key={option.value} className="flex items-start gap-2">
              <RadioGroupItem
                value={option.value}
                id={`strategy-${option.value}`}
                className="mt-0.5"
              />
              <Label htmlFor={`strategy-${option.value}`} className="cursor-pointer">
                <span className="text-sm font-medium">{option.label}</span>
                <p className="text-xs text-muted-foreground mt-0.5">{option.description}</p>
              </Label>
            </div>
          ))}
        </RadioGroup>
      </div>

      {/* Advanced Options - Model override, with the provider as a filter of the list */}
      <div>
        <button
          type="button"
          onClick={() => setShowAdvanced(!showAdvanced)}
          className="flex items-center gap-1.5 text-sm font-medium text-muted-foreground hover:text-foreground transition-colors"
        >
          <ChevronDown
            className={`h-4 w-4 transition-transform ${showAdvanced ? 'rotate-0' : '-rotate-90'}`}
          />
          Advanced Options
          {modelOverride && (
            <span className="ml-1.5 text-xs bg-amber-100 text-amber-800 px-1.5 py-0.5 rounded">
              Override active
            </span>
          )}
        </button>
        {showAdvanced && (
          <div className="mt-3 space-y-3 pl-6 border-l-2 border-muted">
            <div className="flex gap-4 items-end">
              <div className="w-48">
                <Label htmlFor="provider-filter" className="text-sm">
                  Provider
                </Label>
                <Select
                  value={providerFilter ?? '__none__'}
                  onValueChange={value => {
                    const provider = value === '__none__' ? null : value;
                    chooseProviderFilter(
                      provider,
                      provider ? (PROVIDER_MODELS[provider] ?? []).map(model => model.value) : []
                    );
                  }}
                >
                  <SelectTrigger id="provider-filter" className="mt-1">
                    <SelectValue placeholder="Agent default" />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="__none__">Agent default</SelectItem>
                    {Object.keys(PROVIDER_MODELS).map(provider => (
                      <SelectItem key={provider} value={provider}>
                        {provider}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </div>
              <div className="flex-1">
                <Label htmlFor="model-override" className="text-sm">
                  Model Override
                </Label>
                <Select
                  value={modelOverride ?? '__none__'}
                  onValueChange={value => setModelOverride(value === '__none__' ? null : value)}
                  disabled={!providerFilter}
                >
                  <SelectTrigger id="model-override" className="mt-1">
                    <SelectValue
                      placeholder={providerFilter ? 'Select model...' : 'Select provider first'}
                    />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="__none__">Agent default model</SelectItem>
                    {providerFilter &&
                      PROVIDER_MODELS[providerFilter]?.map(model => (
                        <SelectItem key={model.value} value={model.value}>
                          {model.label}
                          {model.description && ` - ${model.description}`}
                        </SelectItem>
                      ))}
                  </SelectContent>
                </Select>
              </div>
              <Button
                variant="ghost"
                size="sm"
                onClick={resetOverrides}
                disabled={!modelOverride && !providerFilter}
                className="shrink-0"
              >
                <RotateCcw className="h-3.5 w-3.5 mr-1.5" />
                Reset
              </Button>
            </div>
            <p className="text-xs text-muted-foreground">
              Override the agent&apos;s model for this request. The provider only filters the list:
              the model decides which one answers. Leave empty to use the agent&apos;s model.
              Multi-Model asks its own models and ignores the override (#5478).
            </p>
          </div>
        )}
      </div>

      {/* System Message */}
      <div>
        <label htmlFor="system-message" className="text-sm font-medium mb-2 block">
          System Message (optional)
          {systemMessage.trim() && (
            <span className="ml-1.5 text-xs bg-amber-100 text-amber-800 px-1.5 py-0.5 rounded">
              System override active
            </span>
          )}
        </label>
        <Textarea
          id="system-message"
          placeholder="Replace the agent's system prompt..."
          value={systemMessage}
          onChange={e => setSystemMessage(e.target.value)}
          rows={2}
          aria-describedby="system-message-help system-message-count"
          aria-invalid={systemMessage.length > SYSTEM_MESSAGE_MAX}
          className="resize-none text-sm"
        />
        <div className="mt-1 flex justify-between gap-4 text-xs text-muted-foreground">
          <p id="system-message-help">
            Replaces the agent&apos;s system prompt in the chat and in Compare; the agent&apos;s
            language instruction stays in front. Not saved, and cleared when you choose another
            agent. A scenario sends its own system message, or none.
          </p>
          <span
            id="system-message-count"
            className={`shrink-0 tabular-nums ${
              systemMessage.length > SYSTEM_MESSAGE_MAX ? 'text-destructive-text' : ''
            }`}
          >
            {systemMessage.length} / {SYSTEM_MESSAGE_MAX}
          </span>
        </div>
      </div>

      {/* Main Layout */}
      <div className="grid grid-cols-3 gap-6">
        <div className="col-span-2">
          <ChatInterface
            agentId={selectedAgentId}
            onSendMessage={handleSendMessage}
            sendBlockedReason={sendBlockedReason}
          />
        </div>
        <div>
          <Tabs defaultValue="debug" className="w-full">
            <TabsList className="grid w-full grid-cols-4">
              <TabsTrigger value="debug">Debug</TabsTrigger>
              <TabsTrigger value="context">RAG</TabsTrigger>
              <TabsTrigger value="compare">Compare</TabsTrigger>
              <TabsTrigger value="scenarios">Scenarios</TabsTrigger>
            </TabsList>
            <TabsContent value="debug" className="mt-4">
              <DebugPanel />
            </TabsContent>
            <TabsContent value="context" className="mt-4">
              <RagContextViewer />
            </TabsContent>
            <TabsContent value="compare" className="mt-4">
              <ComparisonView agentId={selectedAgentId} />
            </TabsContent>
            <TabsContent value="scenarios" className="mt-4">
              <ScenarioManager
                agentDefinitionId={selectedAgentId}
                onRunScenario={handleRunScenario}
              />
            </TabsContent>
          </Tabs>
        </div>
      </div>
    </div>
  );
}
