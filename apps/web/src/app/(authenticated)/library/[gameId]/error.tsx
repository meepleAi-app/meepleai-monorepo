/**
 * Error boundary of `/library/[gameId]` (Issue #3513; #5315). It is the only one under the segment, so it also catches
 * the chat (`/agent`), the KB, the libro game's play and the toolkit: a page that broke while rendering, maybe with the
 * game read fine. It says so — not that the game did not load — with «Riprova» and the way back to the library.
 */

'use client';

import { useEffect } from 'react';

import { LibraryGamePageError } from '@/components/features/game-page/LibraryGameStates';
import { logger } from '@/lib/logger';

interface ErrorProps {
  error: Error & { digest?: string };
  reset: () => void;
}

export default function LibraryGameDetailError({ error, reset }: ErrorProps) {
  useEffect(() => {
    logger.error('Library Game Detail Error:', error);
  }, [error]);

  return <LibraryGamePageError onRetry={reset} />;
}
