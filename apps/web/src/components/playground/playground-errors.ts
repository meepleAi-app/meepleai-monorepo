/**
 * #5387 — what the admin reads when the API refuses a playground request.
 *
 * A 422 carries a generic `message` ("One or more validation errors occurred") and the reasons in `errors`, one list
 * per field. The chat and the scenario editor showed the status or the generic message, never the reason: since the
 * chat's validator runs, an over-long question answers 422, and the admin read only "HTTP 422".
 */
import { ValidationError } from '@/lib/api/core/errors';

/** The reasons of a 422 body or a ValidationError, in order; empty when there are none. */
function reasonsOf(errors: unknown): string[] {
  if (!errors || typeof errors !== 'object') return [];
  return Object.values(errors as Record<string, unknown>)
    .flatMap(value => (Array.isArray(value) ? value : [value]))
    .filter((reason): reason is string => typeof reason === 'string' && reason.length > 0);
}

/** The error to throw for a chat response that is not ok: the server's reason when it gave one, the status otherwise. */
export async function chatFailure(response: Response): Promise<Error> {
  let reason = `HTTP ${response.status}`;
  try {
    const body: unknown = await response.json();
    if (body && typeof body === 'object') {
      const { errors, message } = body as { errors?: unknown; message?: unknown };
      const reasons = reasonsOf(errors);
      if (reasons.length > 0) reason = reasons.join('; ');
      else if (typeof message === 'string' && message) reason = message;
    }
  } catch {
    // Not JSON: the status is all there is.
  }

  return new Error(reason);
}

/** The toast for a refused scenario save: the fields' reasons for a 422, the server's message otherwise. */
export function scenarioFailure(error: unknown, fallback: string): string {
  if (!(error instanceof Error) || !error.message) return fallback;
  const reasons = error instanceof ValidationError ? reasonsOf(error.validationErrors) : [];
  return `${fallback}: ${reasons.length > 0 ? reasons.join('; ') : error.message}`;
}
