/**
 * Playground Test Scenario Types
 * Issue #4396 - Backend entity: PlaygroundTestScenario
 * Issue #4391 - Frontend CRUD UI
 *
 * #5387: the types were written before the backend and never matched it (userMessage, systemMessage,
 * expectedTopics): the list, the edit and the save all failed. They now follow the API's contract, a list of
 * messages, and the responses are checked with Zod, which accepts the nulls the API sends.
 */
import { z } from 'zod';

/** One message of a scenario, as the API returns it. */
/**
 * #5387: rows saved before the API checked them can hold a null role, content or tag. One such row failed the whole
 * list, and the tab showed none of the agent's scenarios: a null reads as empty, a null tag is dropped.
 */
const textOrEmpty = z
  .string()
  .nullable()
  .transform(value => value ?? '');

export const ScenarioMessageSchema = z.object({
  role: textOrEmpty,
  content: textOrEmpty,
  delayMs: z.number().int().nullable().optional(),
});

export const PlaygroundTestScenarioSchema = z.object({
  id: z.string(),
  name: z.string(),
  description: z.string(),
  category: z.string(),
  messages: z.array(ScenarioMessageSchema),
  expectedOutcome: z.string().nullable().optional(),
  agentDefinitionId: z.string().nullable().optional(),
  tags: z
    .array(z.string().nullable())
    .transform(tags => tags.filter((tag): tag is string => tag !== null)),
  createdBy: z.string().nullable(), // #5515: null when the author's account was deleted
  createdAt: z.string(),
  updatedAt: z.string().nullable().optional(),
  isActive: z.boolean(),
});

/** GET /api/v1/admin/playground/scenarios answers with an envelope, not a bare array. */
export const PlaygroundTestScenarioListSchema = z.object({
  success: z.boolean().optional(),
  scenarios: z.array(PlaygroundTestScenarioSchema),
  count: z.number().optional(),
});

export type ScenarioMessageDto = z.infer<typeof ScenarioMessageSchema>;
export type PlaygroundTestScenarioDto = z.infer<typeof PlaygroundTestScenarioSchema>;

/** A message as the API takes it: role user, assistant or system. */
export interface ScenarioMessageInput {
  role: string;
  content: string;
  delayMs?: number | null;
}

/** The body of POST: the API refuses a field it does not know. */
export interface CreatePlaygroundTestScenario {
  name: string;
  description: string;
  category: string;
  messages: ScenarioMessageInput[];
  expectedOutcome: string | null;
  agentDefinitionId: string;
  tags: string[];
}

/** The body of PUT: the same, without the agent. */
export interface UpdatePlaygroundTestScenario {
  name: string;
  description: string;
  category: string;
  messages: ScenarioMessageInput[];
  expectedOutcome: string | null;
  tags: string[];
}
