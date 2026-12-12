/**
 * Error boundary of the game page (`/library/[gameId]`, Issue #3513; #5315): the same error state the page shows when
 * the game does not load, with «Riprova» and the way back to the library.
 */

'use client';

import { useEffect } from 'react';

import { logger } from '@/lib/logger';

import { LibraryGameError } from './_components/LibraryGameStates';

interface ErrorProps {
  error: Error & { digest?: string };
  reset: () => void;
}

export default function LibraryGameDetailError({ error, reset }: ErrorProps) {
  useEffect(() => {
    logger.error('Library Game Detail Error:', error);
  }, [error]);

  return <LibraryGameError onRetry={reset} />;
}
