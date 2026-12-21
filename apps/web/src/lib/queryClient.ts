/**
 * TanStack Query Configuration
 *
 * Issue #1079: FE-IMP-003 — TanStack Query Data Layer
 *
 * Provides singleton QueryClient with optimized defaults:
 * - 5min staleTime (reduce unnecessary refetches)
 * - 1 retry on a failed query; mutations are not resent on their own (#4735)
 * - Error logging with correlation IDs
 *
 * Next.js 16 App Router pattern:
 * - Server: New QueryClient per request
 * - Client: Singleton instance
 */

import { isServer, QueryClient, DefaultOptions } from '@tanstack/react-query';

import { createErrorContext } from '@/lib/errors';
import { logger } from '@/lib/logger';

/**
 * Default options for all queries and mutations
 */
const defaultOptions: DefaultOptions = {
  queries: {
    // Data stays fresh for 5 minutes (reduce API calls)
    staleTime: 5 * 60 * 1000,

    // Retry failed requests once
    retry: 1,

    // Refetch on window focus (user returned to tab)
    refetchOnWindowFocus: true,

    // Don't refetch on mount if data is fresh
    refetchOnMount: false,
  },
  mutations: {
    // A mutation is not resent on its own (#4735): the server may have run the write even when the
    // answer is an error, and a second send duplicates it (#4692, #4720). One that is safe to repeat
    // asks for `retry` itself.
    retry: false,

    // Log mutation errors
    onError: error => {
      logger.error(
        'Mutation error',
        error instanceof Error ? error : new Error(String(error)),
        createErrorContext('QueryClient', 'mutation')
      );
    },
  },
};

/**
 * Factory function to create a new QueryClient
 *
 * Exported so that a test can render under the production defaults (#4387): with a bare
 * `new QueryClient()` a query refetches on mount, while here `refetchOnMount` is false, and a
 * test written on the bare client proves a behaviour the app does not have.
 */
export function makeQueryClient(): QueryClient {
  return new QueryClient({
    defaultOptions,
  });
}

// Browser singleton instance
let browserQueryClient: QueryClient | undefined = undefined;

/**
 * Get or create QueryClient
 *
 * Next.js 16 pattern:
 * - Server (SSR): Always creates new client per request
 * - Client (CSR): Returns singleton for entire session
 */
export function getQueryClient(): QueryClient {
  if (isServer) {
    // Server: Always create new client (prevent data leakage between requests)
    return makeQueryClient();
  } else {
    // Browser: Create singleton on first call
    if (!browserQueryClient) {
      browserQueryClient = makeQueryClient();
    }
    return browserQueryClient;
  }
}
