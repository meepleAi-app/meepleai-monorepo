/**
 * #5387 — the scenario form and the API's contract.
 *
 * The form edits one user message and an optional system message, the two the playground sends when a scenario
 * runs (the system message in place of the agent's prompt, since #5423). A scenario holds a list of messages: an edit
 * replaces the first user and the first system message and keeps every other message where it was, and keeps the
 * category the scenario had. Pure functions, so the body that reaches the API is tested against the same file the
 * backend test sends (tests/fixtures/contracts/playground-scenario-*.json).
 */
import type {
  CreatePlaygroundTestScenario,
  PlaygroundTestScenarioDto,
  ScenarioMessageDto,
  ScenarioMessageInput,
  UpdatePlaygroundTestScenario,
} from '@/lib/api/schemas/playground-scenarios.schemas';

/** The validator's limits (CreatePlaygroundTestScenarioCommandValidator, PlaygroundLimits). */
export const SCENARIO_LIMITS = {
  nameMin: 3,
  nameMax: 200,
  descriptionMax: 2000,
  /** A user message is what the chat receives when the scenario runs: the chat's limit. */
  userMessageMax: 4000,
  systemMessageMax: 5000,
  expectedOutcomeMax: 2000,
  tagsMax: 20,
  tagMax: 50,
  messagesMax: 50,
} as const;

/** A scenario made from the form has no category of its own. */
export const NEW_SCENARIO_CATEGORY = 'Custom';

export interface ScenarioFormData {
  name: string;
  description: string;
  userMessage: string;
  systemMessage: string;
  expectedOutcome: string;
  tags: string;
}

export const emptyScenarioForm: ScenarioFormData = {
  name: '',
  description: '',
  userMessage: '',
  systemMessage: '',
  expectedOutcome: '',
  tags: '',
};

function hasRole(message: { role: string }, role: string): boolean {
  return message.role.trim().toLowerCase() === role;
}

function parseTags(text: string): string[] {
  return text
    .split(',')
    .map(tag => tag.trim())
    .filter(Boolean);
}

function toInput(message: ScenarioMessageDto): ScenarioMessageInput {
  return message.delayMs != null
    ? { role: message.role, content: message.content, delayMs: message.delayMs }
    : { role: message.role, content: message.content };
}

/** The message and the system message the playground sends when the scenario runs: null for none, the agent's own. */
export function runMessages(scenario: PlaygroundTestScenarioDto): {
  userMessage: string;
  systemMessage: string | null;
} {
  return {
    userMessage: scenario.messages.find(m => hasRole(m, 'user'))?.content ?? '',
    systemMessage: scenario.messages.find(m => hasRole(m, 'system'))?.content ?? null,
  };
}

export function scenarioToForm(scenario: PlaygroundTestScenarioDto): ScenarioFormData {
  const { userMessage, systemMessage } = runMessages(scenario);
  return {
    name: scenario.name,
    description: scenario.description,
    userMessage,
    systemMessage: systemMessage ?? '',
    expectedOutcome: scenario.expectedOutcome ?? '',
    tags: scenario.tags.join(', '),
  };
}

/**
 * The messages to save. A new scenario: the system message, if any, then the user message. An edit: the first
 * system and the first user message take the form's text (a cleared system message goes away, a new one comes
 * first), every other message stays as it was.
 */
export function formToMessages(
  form: ScenarioFormData,
  existing?: readonly ScenarioMessageDto[]
): ScenarioMessageInput[] {
  const user = form.userMessage.trim();
  const system = form.systemMessage.trim();
  if (!existing) {
    return [
      ...(system ? [{ role: 'system', content: system }] : []),
      { role: 'user', content: user },
    ];
  }

  const messages: ScenarioMessageInput[] = [];
  let systemSeen = false;
  let userSeen = false;
  for (const message of existing) {
    if (!systemSeen && hasRole(message, 'system')) {
      systemSeen = true;
      if (system) messages.push({ ...toInput(message), content: system });
      continue;
    }

    if (!userSeen && hasRole(message, 'user')) {
      userSeen = true;
      messages.push({ ...toInput(message), content: user });
      continue;
    }

    messages.push(toInput(message));
  }

  if (!systemSeen && system) messages.unshift({ role: 'system', content: system });
  if (!userSeen) messages.push({ role: 'user', content: user });
  return messages;
}

export function formToCreate(
  form: ScenarioFormData,
  agentDefinitionId: string
): CreatePlaygroundTestScenario {
  return {
    name: form.name.trim(),
    description: form.description.trim(),
    category: NEW_SCENARIO_CATEGORY,
    messages: formToMessages(form),
    expectedOutcome: form.expectedOutcome.trim() || null,
    agentDefinitionId,
    tags: parseTags(form.tags),
  };
}

export function formToUpdate(
  form: ScenarioFormData,
  scenario: PlaygroundTestScenarioDto
): UpdatePlaygroundTestScenario {
  return {
    name: form.name.trim(),
    description: form.description.trim(),
    category: scenario.category,
    messages: formToMessages(form, scenario.messages),
    expectedOutcome: form.expectedOutcome.trim() || null,
    tags: parseTags(form.tags),
  };
}

/**
 * What the API would refuse with a 422, said before sending; null when the form can be saved. On an edit, pass the
 * scenario's messages: a new system message can take the list past the cap.
 */
export function formProblem(
  form: ScenarioFormData,
  existing?: readonly ScenarioMessageDto[]
): string | null {
  const name = form.name.trim();
  const tags = parseTags(form.tags);
  if (name.length < SCENARIO_LIMITS.nameMin)
    return `Name must be at least ${SCENARIO_LIMITS.nameMin} characters`;
  if (name.length > SCENARIO_LIMITS.nameMax)
    return `Name must not exceed ${SCENARIO_LIMITS.nameMax} characters`;
  if (!form.description.trim()) return 'Description is required';
  if (form.description.trim().length > SCENARIO_LIMITS.descriptionMax)
    return `Description must not exceed ${SCENARIO_LIMITS.descriptionMax} characters`;
  if (!form.userMessage.trim()) return 'User message is required';
  if (form.userMessage.trim().length > SCENARIO_LIMITS.userMessageMax)
    return `User message must not exceed ${SCENARIO_LIMITS.userMessageMax} characters, the playground chat's limit`;
  if (form.systemMessage.trim().length > SCENARIO_LIMITS.systemMessageMax)
    return `System message must not exceed ${SCENARIO_LIMITS.systemMessageMax} characters`;
  if (form.expectedOutcome.trim().length > SCENARIO_LIMITS.expectedOutcomeMax)
    return `Expected outcome must not exceed ${SCENARIO_LIMITS.expectedOutcomeMax} characters`;
  if (tags.length > SCENARIO_LIMITS.tagsMax)
    return `Cannot have more than ${SCENARIO_LIMITS.tagsMax} tags`;
  if (tags.some(tag => tag.length > SCENARIO_LIMITS.tagMax))
    return `A tag must not exceed ${SCENARIO_LIMITS.tagMax} characters`;
  if (formToMessages(form, existing).length > SCENARIO_LIMITS.messagesMax)
    return `A scenario cannot have more than ${SCENARIO_LIMITS.messagesMax} messages`;
  return null;
}
