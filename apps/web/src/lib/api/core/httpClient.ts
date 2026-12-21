/**
 * HTTP Client Core (FE-IMP-005)
 *
 * Base HTTP client with error handling, correlation ID support,
 * and Zod validation for responses.
 */

import { z } from 'zod';

import { getStoredApiKeySync } from './apiKeyStore';
import {
  canExecute as canExecuteCircuit,
  recordSuccess as recordCircuitSuccess,
  recordFailure as recordCircuitFailure,
} from './circuitBreaker';
import { createApiError, NetworkError, SchemaValidationError, ApiError } from './errors';
import { logApiError, logger } from './logger';
import { recordRetryAttempt, recordRetrySuccess, recordRetryFailure } from './metrics';
import { globalRequestCache, CacheKeyOptions } from './requestCache';
import { withRetry, RetryOptions, parseRetryAfter } from './retryPolicy';

export interface HttpClientConfig {
  baseUrl: string;
  fetchImpl?: typeof fetch;
}

export interface RequestOptions extends RequestInit {
  skipErrorLogging?: boolean;
  /** Retry configuration for this request */
  retry?: RetryOptions;
  /** Disable circuit breaker for this request */
  skipCircuitBreaker?: boolean;
  /**
   * Skip request deduplication for this request
   * @default false for GET requests, true for POST/PUT/DELETE
   */
  skipDedup?: boolean;
}

/**
 * Get API base URL from environment with fallback
 *
 * Browser runtime: Always returns empty string to use Next.js API proxy.
 * This prevents CORS issues and ensures cookies (SameSite=Lax) are sent correctly.
 *
 * Server runtime (SSR/middleware): Returns absolute URL from environment or fallback.
 *
 * @see apps/web/src/app/api/v1/[...path]/route.ts - Next.js API proxy
 * @see Issue #2366 - BGG search CORS fix
 */
export function getApiBase(): string {
  // Browser: Always use Next.js API proxy (relative paths, no CORS, cookies work)
  // Skip in test environment to maintain test mock compatibility
  if (typeof window !== 'undefined' && process.env.NODE_ENV !== 'test') {
    return '';
  }

  // Server-side (SSR) / Test: Use absolute URL from environment.
  // Prefer API_BASE_URL (Docker-network hostname like http://api:8080) over
  // NEXT_PUBLIC_API_BASE (which is browser-facing — e.g. http://localhost:8080
  // — and is not reachable from inside the web container).
  // Issue #676: fixes SSR fetch failures during E2E smoke real-backend run.
  const serverBase = process.env.API_BASE_URL?.trim();
  if (serverBase && serverBase !== 'undefined' && serverBase !== 'null') {
    return serverBase;
  }

  const envBase = process.env.NEXT_PUBLIC_API_BASE?.trim();
  if (envBase && envBase !== 'undefined' && envBase !== 'null') {
    return envBase;
  }

  // Fallback for test environment and development SSR
  return 'http://localhost:8080';
}

/**
 * Base URL for SignalR hubs — **always absolute**, never the empty string.
 *
 * 🔴 Questa funzione esiste perché `getApiBase()` sopra NON e' usabile per gli hub, e la
 * differenza non e' deducibile dal nome: nel browser `getApiBase()` ritorna `''` di proposito
 * (#2366), perche' ogni chiamata `/api/v1/*` passa dal proxy Next
 * (`src/app/api/v1/[...path]/route.ts`) — niente CORS, cookie `SameSite=Lax` inviati come
 * same-origin.
 *
 * **Per `/hubs/*` quel proxy non esiste**, e nemmeno un rewrite: `grep -n rewrites
 * next.config.js` non da' nulla. Un URL relativo finisce quindi sull'origine del frontend, dove
 * nessuno serve quel path. Misurato: `POST :3000/hubs/...` risponde 404 con 25 KB di HTML (la
 * pagina 404 di Next), mentre `POST :8080/hubs/gamestate/negotiate` risponde 200 con un
 * `connectionToken`.
 *
 * Il cookie attraversa le due porte, e questo e' stato misurato in Chromium reale, non dedotto:
 * da una pagina `:3000`, `fetch('http://localhost:8080/api/v1/auth/me', {credentials:'include'})`
 * risponde 200 e lo stesso fetch con `credentials:'omit'` risponde 401. Il controllo e'
 * necessario perche' `/hubs/gamestate/negotiate` risponde 200 **anche senza cookie** — non e'
 * autenticato — quindi un 200 sul negotiate non prova niente sul cookie. `SameSite=Lax` non
 * blocca questa richiesta perche' «site» ignora la porta, e in staging frontend e API stanno
 * sotto lo stesso dominio registrabile.
 *
 * Chi aggiunge un hub deve passare da qui: lo impone `local/no-raw-signalr-hub-url`.
 */
export function getHubBase(): string {
  // Browser-facing value: e' l'indirizzo che il browser deve poter raggiungere, quindi
  // NEXT_PUBLIC_API_BASE (http://localhost:8080 in dev) e non API_BASE_URL, che e' l'hostname
  // della rete Docker e non esiste per il browser.
  const envBase = process.env.NEXT_PUBLIC_API_BASE?.trim();
  if (envBase && envBase !== 'undefined' && envBase !== 'null') {
    return envBase.replace(/\/+$/, '');
  }

  // NEXT_PUBLIC_API_BASE e' definita in tutti i compose (dev, test, integration, staging, prod)
  // come build arg, quindi questo ramo e' per lo sviluppo fuori da Docker e per i test.
  return 'http://localhost:8080';
}

/**
 * Base HTTP client with centralized error handling and validation
 */
export class HttpClient {
  private readonly baseUrl: string;
  private readonly fetchImpl: typeof fetch;

  constructor(config?: Partial<HttpClientConfig>) {
    this.baseUrl = config?.baseUrl || getApiBase();
    // Bind fetch to prevent "Illegal invocation" error (client-side only)
    this.fetchImpl =
      config?.fetchImpl || (typeof window !== 'undefined' ? fetch.bind(window) : fetch);
  }

  /**
   * GET request with optional Zod validation, automatic retry, and circuit breaker
   */
  async get<T>(path: string, schema?: z.ZodSchema<T>, options?: RequestOptions): Promise<T | null> {
    // Generate cache key for deduplication (opt-in by default for GET)
    const cacheKey = globalRequestCache.generateKey(
      'GET',
      `${this.baseUrl}${path}`,
      undefined,
      this.getAuthContext(),
      this.getCacheKeyOptions(options)
    );

    // Force skipDedup if custom onRetry callback is present
    const skipDedup =
      options?.retry?.onRetry !== undefined
        ? true // Force skipDedup when custom onRetry callback is present
        : (options?.skipDedup ?? false); // Otherwise use explicit value or default to false for GET

    // Use request cache for deduplication (wraps retry logic)
    return globalRequestCache.dedupe(
      cacheKey,
      async () => {
        // Check circuit breaker before attempting request
        if (!options?.skipCircuitBreaker && !canExecuteCircuit(path)) {
          const error = new Error(
            `Circuit breaker is OPEN for ${path}. Request denied to prevent cascading failures.`
          );
          error.name = 'CircuitBreakerError';
          throw error;
        }

        let retryCount = 0;

        const result = await withRetry(
          async () => {
            try {
              const response = await this.fetchImpl(`${this.baseUrl}${path}`, {
                method: 'GET',
                credentials: 'include',
                headers: this.getHeaders(),
                ...options,
              });

              // 401 returns null for optional authentication (not an error to retry)
              if (response.status === 401) {
                return null;
              }

              if (!response.ok) {
                await this.handleError(path, response, options);
              }

              // #5464: 204 No Content, a read that answers «there is nothing» (the game in progress). There is no body
              // to parse: `response.json()` on it threw «Unexpected end of JSON input», so a successful read reached
              // the caller as an error. The other verbs have had this guard since #4099; `get` was the one left
              // without it, and the answer is `null`, as for a 401: the schema never sees an empty body.
              if (response.status === 204) {
                if (retryCount > 0) {
                  recordRetrySuccess();
                }
                if (!options?.skipCircuitBreaker) {
                  recordCircuitSuccess(path);
                }
                return null;
              }

              const data = await response.json();

              // Validate response with Zod if schema provided
              if (schema) {
                const validated = this.validateResponse(path, data, schema);

                // Track success after retry
                if (retryCount > 0) {
                  recordRetrySuccess();
                }

                // Record circuit breaker success
                if (!options?.skipCircuitBreaker) {
                  recordCircuitSuccess(path);
                }

                return validated;
              }

              // Track success after retry
              if (retryCount > 0) {
                recordRetrySuccess();
              }

              // Record circuit breaker success
              if (!options?.skipCircuitBreaker) {
                recordCircuitSuccess(path);
              }

              return data as T;
            } catch (error) {
              // Convert fetch errors to NetworkError for retry logic
              if (error instanceof TypeError && error.message.includes('fetch')) {
                throw new NetworkError({
                  message: `Network error for ${path}: ${error.message}`,
                  endpoint: path,
                });
              }
              throw error;
            }
          },
          {
            ...options?.retry,
            onRetry: (attempt, error, delayMs) => {
              retryCount = attempt;

              // Check for Retry-After header for adaptive backoff
              if (error instanceof ApiError && error.response) {
                const retryAfterHeader = error.response.headers.get('Retry-After');
                const retryAfterMs = parseRetryAfter(retryAfterHeader);

                if (retryAfterMs) {
                  logger.info(
                    `[AdaptiveBackoff] Server requested delay via Retry-After header for ${path}: ${retryAfterMs}ms`
                  );
                }
              }

              // Record metrics for each retry
              const statusCode = error instanceof ApiError ? error.statusCode : undefined;
              recordRetryAttempt(path, statusCode, delayMs);

              // Call user-provided callback if exists
              if (options?.retry?.onRetry) {
                options.retry.onRetry(attempt, error, delayMs);
              }
            },
          }
        ).catch(error => {
          // Track failure after all retries exhausted
          if (retryCount > 0) {
            recordRetryFailure();
          }

          // Record circuit breaker failure
          if (!options?.skipCircuitBreaker) {
            recordCircuitFailure(path);
          }

          throw error;
        });

        return result;
      },
      skipDedup // Deduplication disabled if custom onRetry callback or skipDedup is true
    );
  }

  /**
   * POST request with optional Zod validation and automatic retry
   */
  async post<T>(
    path: string,
    body?: unknown,
    schema?: z.ZodSchema<T>,
    options?: RequestOptions
  ): Promise<T> {
    // Generate cache key for deduplication (opt-out by default for POST)
    const cacheKey = globalRequestCache.generateKey(
      'POST',
      `${this.baseUrl}${path}`,
      body,
      this.getAuthContext(),
      this.getCacheKeyOptions(options)
    );

    // Force skipDedup if custom onRetry callback is present
    const skipDedup =
      options?.retry?.onRetry !== undefined
        ? true // Force skipDedup when custom onRetry callback is present
        : (options?.skipDedup ?? true); // Otherwise use explicit value or default to true for POST

    // Use request cache for deduplication (wraps retry logic)
    return globalRequestCache.dedupe(
      cacheKey,
      async () => {
        // Check circuit breaker before attempting request
        if (!options?.skipCircuitBreaker && !canExecuteCircuit(path)) {
          const error = new Error(
            `Circuit breaker is OPEN for ${path}. Request denied to prevent cascading failures.`
          );
          error.name = 'CircuitBreakerError';
          throw error;
        }

        let retryCount = 0;

        const result = await withRetry(
          async () => {
            try {
              const response = await this.fetchImpl(`${this.baseUrl}${path}`, {
                method: 'POST',
                credentials: 'include',
                headers: {
                  ...this.getHeaders(),
                  'Content-Type': 'application/json',
                },
                body: JSON.stringify(body ?? {}),
                ...options,
              });

              if (response.status === 401) {
                const error = await createApiError(path, response);
                if (!options?.skipErrorLogging) {
                  logApiError(error);
                }
                throw error;
              }

              if (!response.ok) {
                await this.handleError(path, response, options);
              }

              // Handle 204 No Content (no body to parse)
              if (response.status === 204) {
                // Track success after retry
                if (retryCount > 0) {
                  recordRetrySuccess();
                }
                // Record circuit breaker success
                if (!options?.skipCircuitBreaker) {
                  recordCircuitSuccess(path);
                }
                return undefined as T;
              }

              const data = await this.readBodyNotRetried('POST', path, () => response.json());

              // Validate response with Zod if schema provided
              if (schema) {
                const validated = this.validateResponse(path, data, schema);
                // Track success after retry
                if (retryCount > 0) {
                  recordRetrySuccess();
                }
                // Record circuit breaker success
                if (!options?.skipCircuitBreaker) {
                  recordCircuitSuccess(path);
                }
                return validated;
              }

              // Track success after retry
              if (retryCount > 0) {
                recordRetrySuccess();
              }

              // Record circuit breaker success
              if (!options?.skipCircuitBreaker) {
                recordCircuitSuccess(path);
              }

              return data as T;
            } catch (error) {
              // Convert fetch errors to NetworkError for retry logic
              if (error instanceof TypeError && error.message.includes('fetch')) {
                throw new NetworkError({
                  message: `Network error for ${path}: ${error.message}`,
                  endpoint: path,
                });
              }
              throw error;
            }
          },
          {
            ...options?.retry,
            onRetry: (attempt, error, delayMs) => {
              retryCount = attempt;
              // Record metrics for each retry
              const statusCode = error instanceof ApiError ? error.statusCode : undefined;
              recordRetryAttempt(path, statusCode, delayMs);

              // Call user-provided callback if exists
              if (options?.retry?.onRetry) {
                options.retry.onRetry(attempt, error, delayMs);
              }
            },
          }
        ).catch(error => {
          // Track failure after all retries exhausted
          if (retryCount > 0) {
            recordRetryFailure();
          }

          // Record circuit breaker failure
          if (!options?.skipCircuitBreaker) {
            recordCircuitFailure(path);
          }

          throw error;
        });

        return result;
      },
      skipDedup // Deduplication disabled if custom onRetry callback or skipDedup is true
    );
  }

  /**
   * PUT request with optional Zod validation and automatic retry
   */
  async put<T>(
    path: string,
    body: unknown,
    schema?: z.ZodSchema<T>,
    options?: RequestOptions
  ): Promise<T> {
    // Generate cache key for deduplication (opt-out by default for PUT)
    const cacheKey = globalRequestCache.generateKey(
      'PUT',
      `${this.baseUrl}${path}`,
      body,
      this.getAuthContext(),
      this.getCacheKeyOptions(options)
    );

    // Force skipDedup if custom onRetry callback is present
    const skipDedup =
      options?.retry?.onRetry !== undefined
        ? true // Force skipDedup when custom onRetry callback is present
        : (options?.skipDedup ?? true); // Otherwise use explicit value or default to true for PUT

    // Use request cache for deduplication (wraps retry logic)
    return globalRequestCache.dedupe(
      cacheKey,
      async () => {
        // Check circuit breaker before attempting request
        if (!options?.skipCircuitBreaker && !canExecuteCircuit(path)) {
          const error = new Error(
            `Circuit breaker is OPEN for ${path}. Request denied to prevent cascading failures.`
          );
          error.name = 'CircuitBreakerError';
          throw error;
        }

        let retryCount = 0;

        const result = await withRetry(
          async () => {
            try {
              const response = await this.fetchImpl(`${this.baseUrl}${path}`, {
                method: 'PUT',
                credentials: 'include',
                headers: {
                  ...this.getHeaders(),
                  'Content-Type': 'application/json',
                },
                body: JSON.stringify(body),
                ...options,
              });

              if (response.status === 401) {
                const error = await createApiError(path, response);
                if (!options?.skipErrorLogging) {
                  logApiError(error);
                }
                throw error;
              }

              if (!response.ok) {
                await this.handleError(path, response, options);
              }

              // #4099: Handle 204 No Content (no body to parse). PUT era l'unico verbo senza
              // questa guardia — POST, PATCH e DELETE la hanno — e quindici endpoint `MapPut` del
              // backend rispondono 204. Il `response.json()` su corpo vuoto lanciava
              // «Unexpected end of JSON input», quindi un salvataggio RIUSCITO si presentava alla
              // UI come un errore: l'edit admin del catalogo mostrava l'alert e non chiudeva il
              // drawer mentre il dato era gia' persistito.
              if (response.status === 204) {
                if (retryCount > 0) {
                  recordRetrySuccess();
                }
                if (!options?.skipCircuitBreaker) {
                  recordCircuitSuccess(path);
                }
                return undefined as T;
              }

              const data = await this.readBodyNotRetried('PUT', path, () => response.json());

              // Validate response with Zod if schema provided
              if (schema) {
                const validated = this.validateResponse(path, data, schema);
                // Track success after retry
                if (retryCount > 0) {
                  recordRetrySuccess();
                }
                // Record circuit breaker success
                if (!options?.skipCircuitBreaker) {
                  recordCircuitSuccess(path);
                }
                return validated;
              }

              // Track success after retry
              if (retryCount > 0) {
                recordRetrySuccess();
              }

              // Record circuit breaker success
              if (!options?.skipCircuitBreaker) {
                recordCircuitSuccess(path);
              }

              return data as T;
            } catch (error) {
              // Convert fetch errors to NetworkError for retry logic
              if (error instanceof TypeError && error.message.includes('fetch')) {
                throw new NetworkError({
                  message: `Network error for ${path}: ${error.message}`,
                  endpoint: path,
                });
              }
              throw error;
            }
          },
          {
            ...options?.retry,
            onRetry: (attempt, error, delayMs) => {
              retryCount = attempt;
              // Record metrics for each retry
              const statusCode = error instanceof ApiError ? error.statusCode : undefined;
              recordRetryAttempt(path, statusCode, delayMs);

              // Call user-provided callback if exists
              if (options?.retry?.onRetry) {
                options.retry.onRetry(attempt, error, delayMs);
              }
            },
          }
        ).catch(error => {
          // Track failure after all retries exhausted
          if (retryCount > 0) {
            recordRetryFailure();
          }

          // Record circuit breaker failure
          if (!options?.skipCircuitBreaker) {
            recordCircuitFailure(path);
          }

          throw error;
        });

        return result;
      },
      skipDedup // Deduplication disabled if custom onRetry callback or skipDedup is true
    );
  }

  /**
   * PATCH request with optional Zod validation and automatic retry (for partial updates)
   */
  async patch<T>(
    path: string,
    body: unknown,
    schema?: z.ZodSchema<T>,
    options?: RequestOptions
  ): Promise<T> {
    // Generate cache key for deduplication (opt-out by default for PATCH)
    const cacheKey = globalRequestCache.generateKey(
      'PATCH',
      `${this.baseUrl}${path}`,
      body,
      this.getAuthContext(),
      this.getCacheKeyOptions(options)
    );

    const skipDedup = options?.retry?.onRetry !== undefined ? true : (options?.skipDedup ?? true);

    return globalRequestCache.dedupe(
      cacheKey,
      async () => {
        if (!options?.skipCircuitBreaker && !canExecuteCircuit(path)) {
          const error = new Error(
            `Circuit breaker is OPEN for ${path}. Request denied to prevent cascading failures.`
          );
          error.name = 'CircuitBreakerError';
          throw error;
        }

        let retryCount = 0;

        const result = await withRetry(
          async () => {
            try {
              const response = await this.fetchImpl(`${this.baseUrl}${path}`, {
                method: 'PATCH',
                credentials: 'include',
                headers: {
                  ...this.getHeaders(),
                  'Content-Type': 'application/json',
                },
                body: JSON.stringify(body),
                ...options,
              });

              if (response.status === 401) {
                const error = await createApiError(path, response);
                if (!options?.skipErrorLogging) {
                  logApiError(error);
                }
                throw error;
              }

              if (!response.ok) {
                await this.handleError(path, response, options);
              }

              // Handle 204 No Content (no body to parse)
              if (response.status === 204) {
                if (retryCount > 0) {
                  recordRetrySuccess();
                }
                if (!options?.skipCircuitBreaker) {
                  recordCircuitSuccess(path);
                }
                return undefined as T;
              }

              const data = await this.readBodyNotRetried('PATCH', path, () => response.json());

              if (schema) {
                const validated = this.validateResponse(path, data, schema);
                if (retryCount > 0) {
                  recordRetrySuccess();
                }
                if (!options?.skipCircuitBreaker) {
                  recordCircuitSuccess(path);
                }
                return validated;
              }

              if (retryCount > 0) {
                recordRetrySuccess();
              }

              if (!options?.skipCircuitBreaker) {
                recordCircuitSuccess(path);
              }

              return data as T;
            } catch (error) {
              if (error instanceof TypeError && error.message.includes('fetch')) {
                throw new NetworkError({
                  message: `Network error for ${path}: ${error.message}`,
                  endpoint: path,
                });
              }
              throw error;
            }
          },
          {
            ...options?.retry,
            onRetry: (attempt, error, delayMs) => {
              retryCount = attempt;
              const statusCode = error instanceof ApiError ? error.statusCode : undefined;
              recordRetryAttempt(path, statusCode, delayMs);

              if (options?.retry?.onRetry) {
                options.retry.onRetry(attempt, error, delayMs);
              }
            },
          }
        ).catch(error => {
          if (retryCount > 0) {
            recordRetryFailure();
          }

          if (!options?.skipCircuitBreaker) {
            recordCircuitFailure(path);
          }

          throw error;
        });

        return result;
      },
      skipDedup
    );
  }

  /**
   * DELETE request with automatic retry
   */
  async delete(path: string, options?: RequestOptions): Promise<void> {
    // DELETE returns 204 NoContent, no body to parse
    await this.sendDelete('DELETE', path, options, async () => undefined);
  }

  /**
   * DELETE request that also returns the body the server sent back (204 → null).
   *
   * For endpoints that answer 200 with an outcome instead of deleting, e.g. a PDF still used by other
   * games: `delete()` discards the body of every 2xx, so the caller could not tell the two apart.
   */
  async deleteWithResult<T>(
    path: string,
    schema?: z.ZodSchema<T>,
    options?: RequestOptions
  ): Promise<T | null> {
    return this.sendDelete('DELETE:result', path, options, async response => {
      if (response.status === 204) {
        return null;
      }

      const data = await response.json();
      return schema ? this.validateResponse(path, data, schema) : (data as T);
    });
  }

  /**
   * Reads a response body from inside a `withRetry` callback without letting a failed read be retried.
   *
   * The request already reached the server, so sending it again because its answer was cut short would
   * repeat a mutation that ran (a duplicate, or a 404/409 for an operation that succeeded). The retry
   * policy treats any `TypeError` mentioning "fetch" as a network error, and that is exactly what
   * `response.json()` rejects with when the connection drops mid-body (measured in Chromium). So a
   * `TypeError` is rethrown as a plain `Error` (original in `cause`), which `isRetryableError` never
   * retries. Every other error already is not retried, and keeps its type (a `SyntaxError` from a body
   * that is not JSON, an `AbortError`, an `ApiError` from a schema check). Not for `get`: it is
   * idempotent, and trying again recovers the body.
   */
  private async readBodyNotRetried<T>(
    method: string,
    path: string,
    read: () => Promise<T>
  ): Promise<T> {
    try {
      return await read();
    } catch (error) {
      if (!(error instanceof TypeError)) {
        throw error;
      }
      throw new Error(
        `Could not read the response of ${method} ${path}: ${error instanceof Error ? error.message : String(error)}`,
        { cause: error }
      );
    }
  }

  /**
   * Shared DELETE pipeline (dedup, circuit breaker, retry). `readResult` runs once the response is known
   * to be 2xx; a failure there is never retried (see `readBodyNotRetried`), so the DELETE is not sent a
   * second time because its answer was malformed or cut short. `cacheMethod` keeps `delete` and
   * `deleteWithResult` on distinct dedup keys: they resolve to different types.
   */
  private async sendDelete<T>(
    cacheMethod: string,
    path: string,
    options: RequestOptions | undefined,
    readResult: (response: Response) => Promise<T>
  ): Promise<T> {
    // Generate cache key for deduplication (opt-out by default for DELETE)
    const cacheKey = globalRequestCache.generateKey(
      cacheMethod,
      `${this.baseUrl}${path}`,
      undefined,
      this.getAuthContext(),
      this.getCacheKeyOptions(options)
    );

    // Force skipDedup if custom onRetry callback is present
    const skipDedup =
      options?.retry?.onRetry !== undefined
        ? true // Force skipDedup when custom onRetry callback is present
        : (options?.skipDedup ?? true); // Otherwise use explicit value or default to true for DELETE

    // Use request cache for deduplication (wraps retry logic)
    return globalRequestCache.dedupe(
      cacheKey,
      async () => {
        // Check circuit breaker before attempting request
        if (!options?.skipCircuitBreaker && !canExecuteCircuit(path)) {
          const error = new Error(
            `Circuit breaker is OPEN for ${path}. Request denied to prevent cascading failures.`
          );
          error.name = 'CircuitBreakerError';
          throw error;
        }

        let retryCount = 0;

        return await withRetry(
          async () => {
            try {
              const response = await this.fetchImpl(`${this.baseUrl}${path}`, {
                method: 'DELETE',
                credentials: 'include',
                headers: this.getHeaders(),
                ...options,
              });

              if (response.status === 401) {
                const error = await createApiError(path, response);
                if (!options?.skipErrorLogging) {
                  logApiError(error);
                }
                throw error;
              }

              if (!response.ok) {
                await this.handleError(path, response, options);
              }

              const result = await this.readBodyNotRetried('DELETE', path, () =>
                readResult(response)
              );

              // Track success after retry
              if (retryCount > 0) {
                recordRetrySuccess();
              }

              // Record circuit breaker success
              if (!options?.skipCircuitBreaker) {
                recordCircuitSuccess(path);
              }

              return result;
            } catch (error) {
              // Convert fetch errors to NetworkError for retry logic
              if (error instanceof TypeError && error.message.includes('fetch')) {
                throw new NetworkError({
                  message: `Network error for ${path}: ${error.message}`,
                  endpoint: path,
                });
              }
              throw error;
            }
          },
          {
            ...options?.retry,
            onRetry: (attempt, error, delayMs) => {
              retryCount = attempt;
              // Record metrics for each retry
              const statusCode = error instanceof ApiError ? error.statusCode : undefined;
              recordRetryAttempt(path, statusCode, delayMs);

              // Call user-provided callback if exists
              if (options?.retry?.onRetry) {
                options.retry.onRetry(attempt, error, delayMs);
              }
            },
          }
        ).catch(error => {
          // Track failure after all retries exhausted
          if (retryCount > 0) {
            recordRetryFailure();
          }

          // Record circuit breaker failure
          if (!options?.skipCircuitBreaker) {
            recordCircuitFailure(path);
          }

          throw error;
        });
      },
      skipDedup // Deduplication disabled if custom onRetry callback or skipDedup is true
    );
  }

  /**
   * POST request for file downloads (blob response) with automatic retry
   */
  async postFile(
    path: string,
    body: unknown,
    options?: RequestOptions
  ): Promise<{ blob: Blob; filename: string }> {
    // Check circuit breaker before attempting request
    if (!options?.skipCircuitBreaker && !canExecuteCircuit(path)) {
      const error = new Error(
        `Circuit breaker is OPEN for ${path}. Request denied to prevent cascading failures.`
      );
      error.name = 'CircuitBreakerError';
      throw error;
    }

    let retryCount = 0;

    const result = await withRetry(
      async () => {
        try {
          const response = await this.fetchImpl(`${this.baseUrl}${path}`, {
            method: 'POST',
            credentials: 'include',
            headers: {
              ...this.getHeaders(),
              'Content-Type': 'application/json',
            },
            body: JSON.stringify(body),
            ...options,
          });

          if (response.status === 401) {
            const error = await createApiError(path, response);
            if (!options?.skipErrorLogging) {
              logApiError(error);
            }
            throw error;
          }

          if (!response.ok) {
            await this.handleError(path, response, options);
          }

          // Extract filename from Content-Disposition header
          const contentDisposition = response.headers.get('Content-Disposition');
          let filename = `download-${Date.now()}`;

          if (contentDisposition) {
            const filenameMatch = contentDisposition.match(
              /filename[^;=\n]*=((['"]).*?\2|[^;\n]*)/
            );
            if (filenameMatch && filenameMatch[1]) {
              filename = filenameMatch[1].replace(/['"]/g, '');
            }
          }

          const blob = await response.blob();

          // Track success after retry
          if (retryCount > 0) {
            recordRetrySuccess();
          }

          // Record circuit breaker success
          if (!options?.skipCircuitBreaker) {
            recordCircuitSuccess(path);
          }

          return { blob, filename };
        } catch (error) {
          // Convert fetch errors to NetworkError for retry logic
          if (error instanceof TypeError && error.message.includes('fetch')) {
            throw new NetworkError({
              message: `Network error for ${path}: ${error.message}`,
              endpoint: path,
            });
          }
          throw error;
        }
      },
      {
        ...options?.retry,
        onRetry: (attempt, error, delayMs) => {
          retryCount = attempt;
          // Record metrics for each retry
          const statusCode = error instanceof ApiError ? error.statusCode : undefined;
          recordRetryAttempt(path, statusCode, delayMs);

          // Call user-provided callback if exists
          if (options?.retry?.onRetry) {
            options.retry.onRetry(attempt, error, delayMs);
          }
        },
      }
    ).catch(error => {
      // Track failure after all retries exhausted
      if (retryCount > 0) {
        recordRetryFailure();
      }

      // Record circuit breaker failure
      if (!options?.skipCircuitBreaker) {
        recordCircuitFailure(path);
      }

      throw error;
    });

    return result;
  }

  /**
   * Get request headers with correlation ID for distributed tracing
   */
  private getHeaders(): HeadersInit {
    const headers: HeadersInit = {};

    const apiKey = getStoredApiKeySync();
    if (apiKey) {
      headers['Authorization'] = `ApiKey ${apiKey}`;
    }

    // Correlation ID for distributed tracing (browser or test mock)
    if (typeof sessionStorage !== 'undefined' && typeof crypto !== 'undefined') {
      let correlationId = sessionStorage.getItem('correlation_id');
      if (!correlationId) {
        correlationId = crypto.randomUUID();
        sessionStorage.setItem('correlation_id', correlationId);
      }
      headers['X-Correlation-ID'] = correlationId;
    }

    return headers;
  }

  /**
   * Get authentication context for cache key generation
   */
  private getAuthContext(): string | undefined {
    const apiKey = getStoredApiKeySync();
    return apiKey ? `apikey:${apiKey}` : undefined;
  }

  /**
   * Extract option-sensitive fields for cache key generation
   * to prevent requests with different options from sharing cached promises.
   *
   * This method extracts only the fields from RequestOptions that affect
   * request behavior (circuit breaker, retry logic) to include in the cache key.
   *
   * Special handling:
   * - Empty options {} is treated as undefined (returns undefined)
   * - Custom onRetry callbacks force deduplication to be disabled (returns undefined)
   *   to ensure each request can use its own callback
   *
   * @param options - The request options to extract cache-sensitive fields from
   * @returns CacheKeyOptions if any relevant fields are present, undefined otherwise
   */
  private getCacheKeyOptions(options?: RequestOptions): CacheKeyOptions | undefined {
    if (!options) {
      return undefined;
    }

    // If custom onRetry callback is present, disable deduplication
    // to ensure each request can execute its own callback
    if (options.retry?.onRetry) {
      return undefined;
    }

    const cacheKeyOptions: CacheKeyOptions = {};
    let hasOptions = false;

    // Include circuit breaker flag
    if (options.skipCircuitBreaker !== undefined) {
      cacheKeyOptions.skipCircuitBreaker = options.skipCircuitBreaker;
      hasOptions = true;
    }

    // Include retry configuration
    if (options.retry) {
      if (options.retry.skipRetry !== undefined) {
        cacheKeyOptions.skipRetry = options.retry.skipRetry;
        hasOptions = true;
      }
      if (options.retry.retryConfig) {
        cacheKeyOptions.retryConfig = options.retry.retryConfig;
        hasOptions = true;
      }
    }

    return hasOptions ? cacheKeyOptions : undefined;
  }

  /**
   * Handle HTTP errors and throw appropriate error types
   */
  private async handleError(
    path: string,
    response: Response,
    options?: RequestOptions
  ): Promise<never> {
    const error = await createApiError(path, response);

    if (!options?.skipErrorLogging) {
      logApiError(error);
    }

    throw error;
  }

  /**
   * Validate response data against Zod schema
   */
  private validateResponse<T>(path: string, data: unknown, schema: z.ZodSchema<T>): T {
    const result = schema.safeParse(data);

    if (!result.success) {
      const error = new SchemaValidationError({
        message: `Response validation failed for ${path}`,
        zodError: result.error,
        endpoint: path,
      });

      logApiError(error);
      throw error;
    }

    return result.data;
  }
}

/**
 * Helper function to trigger file download in browser
 */
export function downloadFile(blob: Blob, filename: string): void {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = filename;
  document.body.appendChild(link);
  link.click();
  document.body.removeChild(link);
  URL.revokeObjectURL(url);
}
