/**
 * Error boundary of `/library/private/[id]` (#5315, review of C4), as for `/library/[gameId]`: the page of a private game
 * broke while rendering, maybe with the game read fine. It says so — not that the game did not load — with «Riprova» and
 * the way back to the private games (the hub of /library does not list them). Without it the nearest boundary was the
 * library's, an `<h2>` in fixed light colours. It also catches the setup of the private toolkit (`/toolkit/configure`).
 */

'use client';

import { useEffect } from 'react';

import {
  LibraryGamePageError,
  PRIVATE_GAMES_BACK,
} from '@/components/features/game-page/LibraryGameStates';
import { logger } from '@/lib/logger';

interface ErrorProps {
  error: Error & { digest?: string };
  reset: () => void;
}

export default function PrivateGameError({ error, reset }: ErrorProps) {
  useEffect(() => {
    logger.error('Private game page error:', error);
  }, [error]);

  return <LibraryGamePageError onRetry={reset} back={PRIVATE_GAMES_BACK} />;
}
