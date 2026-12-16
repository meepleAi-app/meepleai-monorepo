/**
 * Playground Test Scenarios API Client
 * Issue #4391 - Test Scenarios UI CRUD
 * Issue #4396 - Backend entity (separate PR)
 *
 * #5387: the list comes in an envelope ({ scenarios }), and an update answers 204 with no body: the client
 * read the envelope as an array and reported every successful update as a failure.
 */
import { HttpClient } from './core/httpClient';
import {
  PlaygroundTestScenarioListSchema,
  PlaygroundTestScenarioSchema,
  type PlaygroundTestScenarioDto,
  type CreatePlaygroundTestScenario,
  type UpdatePlaygroundTestScenario,
} from './schemas/playground-scenarios.schemas';

const httpClient = new HttpClient({});
const BASE_URL = '/api/v1/admin/playground/scenarios';

export const playgroundScenariosApi = {
  async getAll(params?: { agentDefinitionId?: string }): Promise<PlaygroundTestScenarioDto[]> {
    const searchParams = new URLSearchParams();
    if (params?.agentDefinitionId) searchParams.set('agentDefinitionId', params.agentDefinitionId);

    const query = searchParams.toString();
    const url = query ? `${BASE_URL}?${query}` : BASE_URL;

    const result = await httpClient.get(url, PlaygroundTestScenarioListSchema);
    return result?.scenarios ?? [];
  },

  async getById(id: string): Promise<PlaygroundTestScenarioDto> {
    const result = await httpClient.get(`${BASE_URL}/${id}`, PlaygroundTestScenarioSchema);
    if (!result) throw new Error(`Scenario ${id} not found`);
    return result;
  },

  async create(data: CreatePlaygroundTestScenario): Promise<PlaygroundTestScenarioDto> {
    const result = await httpClient.post(BASE_URL, data, PlaygroundTestScenarioSchema);
    if (!result) throw new Error('Failed to create scenario');
    return result;
  },

  /** 204 No Content: nothing comes back, and nothing is expected. */
  async update(id: string, data: UpdatePlaygroundTestScenario): Promise<void> {
    await httpClient.put(`${BASE_URL}/${id}`, data);
  },

  async delete(id: string): Promise<void> {
    await httpClient.delete(`${BASE_URL}/${id}`);
  },
};
