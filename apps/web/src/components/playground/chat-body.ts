/**
 * #5423 — the body of the playground chat, and the system message's limit.
 *
 * The API had no field for the system message and dropped it without an error; it now has one, and refuses a field it
 * does not know. The page and the comparison build the body here, so it is tested against the same file the backend
 * test sends (tests/fixtures/contracts/playground-chat.json).
 */

/** PlaygroundLimits.AgentPromptMaxLength: the system message replaces an agent's prompt, so it has its limit. */
export const SYSTEM_MESSAGE_MAX = 10_000;

/** What the panel holds: the settings a message is sent with. */
export interface ChatSettings {
  systemMessage: string;
  gameId: string | null;
  strategy: string;
  modelOverride: string | null;
  providerOverride: string | null;
}

/** The panel's settings, from the playground store's state. */
export function chatSettingsOf(state: {
  systemMessage: string;
  currentGameId: string | null;
  strategy: string;
  modelOverride: string | null;
  providerOverride: string | null;
}): ChatSettings {
  return {
    systemMessage: state.systemMessage,
    gameId: state.currentGameId,
    strategy: state.strategy,
    modelOverride: state.modelOverride,
    providerOverride: state.providerOverride,
  };
}

/**
 * The system message a request sends: `undefined` takes the panel's, `null` sends none (the agent's own prompt), a
 * string sends that one. A scenario run passes its own system message or `null`, never the panel's.
 */
export type SystemMessageChoice = string | null | undefined;

/** PlaygroundChatRequest. */
export interface ChatBody {
  message: string;
  systemMessage?: string;
  gameId?: string;
  strategy: string;
  modelOverride?: string;
  providerOverride?: string;
}

/** The system message a request sends, or null for none. A blank one is none, as the API reads it. */
export function chosenSystemMessage(
  panelSystemMessage: string,
  choice: SystemMessageChoice
): string | null {
  const text = choice === undefined ? panelSystemMessage : choice;
  return text?.trim() ? text : null;
}

export function buildChatBody(
  message: string,
  settings: ChatSettings,
  systemMessage: SystemMessageChoice = undefined
): ChatBody {
  const chosen = chosenSystemMessage(settings.systemMessage, systemMessage);
  return {
    message,
    ...(chosen ? { systemMessage: chosen } : {}),
    ...(settings.gameId ? { gameId: settings.gameId } : {}),
    strategy: settings.strategy,
    ...(settings.modelOverride ? { modelOverride: settings.modelOverride } : {}),
    ...(settings.providerOverride ? { providerOverride: settings.providerOverride } : {}),
  };
}

/** Why a system message cannot be sent, or null. Checked before sending: a 422 would say the same, later. */
export function systemMessageProblem(text: string | null): string | null {
  if (text === null || text.length <= SYSTEM_MESSAGE_MAX) return null;
  return `The system message is ${text.length} characters, over the ${SYSTEM_MESSAGE_MAX} an agent prompt can have.`;
}
