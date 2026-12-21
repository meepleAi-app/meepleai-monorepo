/**
 * #5387 — the reason of a refused playground request reaches the admin.
 */
import { describe, expect, it } from 'vitest';

import { ConflictError, ValidationError } from '@/lib/api/core/errors';

import { chatFailure, scenarioFailure } from '../playground-errors';

function jsonResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('chatFailure (#5387)', () => {
  it("gives the validator's reason of a 422, not the status", async () => {
    const response = jsonResponse(422, {
      error: 'validation_error',
      message: 'One or more validation errors occurred',
      errors: { Message: ['Message cannot exceed 4000 characters'] },
    });

    expect((await chatFailure(response)).message).toBe('Message cannot exceed 4000 characters');
  });

  it('gives the message of a body without field errors, and the status of a body that is not JSON', async () => {
    expect((await chatFailure(jsonResponse(404, { message: 'Agent not found' }))).message).toBe(
      'Agent not found'
    );
    expect((await chatFailure(new Response('<html>', { status: 502 }))).message).toBe('HTTP 502');
  });
});

describe('scenarioFailure (#5387)', () => {
  it('names the refused fields of a 422', () => {
    const refused = new ValidationError({
      message: 'One or more validation errors occurred',
      validationErrors: {
        'Messages[2].Content': [
          "A user message must not exceed 4000 characters, the playground chat's limit",
        ],
        Tags: ['Cannot have more than 20 tags'],
      },
    });

    expect(scenarioFailure(refused, 'Failed to update scenario')).toBe(
      "Failed to update scenario: A user message must not exceed 4000 characters, the playground chat's limit; Cannot have more than 20 tags"
    );
  });

  it("gives the server's message of another refusal, and the fallback of something that is not an error", () => {
    const taken = new ConflictError({ message: 'Another scenario already has this name' });

    expect(scenarioFailure(taken, 'Failed to create scenario')).toBe(
      'Failed to create scenario: Another scenario already has this name'
    );
    expect(scenarioFailure('nope', 'Failed to create scenario')).toBe('Failed to create scenario');
  });
});
