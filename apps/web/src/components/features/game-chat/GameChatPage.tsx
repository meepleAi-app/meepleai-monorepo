'use client';

/**
 * GameChatPage — la pagina della chat del gioco (#5367, tappa 3 di #5297, compito C19). Mockup approvato:
 * `admin-mockups/design_files/page-game-chat.html` (state-06-rules-not-ready per le regole non pronte).
 *
 * La montano le due rotte della chat, del catalogo e del gioco privato, col modello della pagina del gioco. Legge lo
 * stato delle regole quando si apre (`useGameRulesStatus`, che le rilegge a ogni apertura) e sceglie:
 * - mentre la prima lettura è in corso, lo scheletro;
 * - con le regole pronte, la chat. Anche quando la lettura fallisce per un guasto: la chat, se non può rispondere, lo
 *   dice. Un rifiuto della chat che cambia l'accesso alle regole le fa rileggere, e la pagina cambia con loro;
 * - altrimenti la testata, col perché al posto del titolo della conversazione e il menu con la sola «Tutte le
 *   conversazioni», e il cancello delle regole (`RulesGate`). Dichiarato il possesso si rileggono le regole e il
 *   dettaglio della libreria, che porta l'accesso alle regole.
 * Le regole in preparazione si rileggono da sole: quando sono pronte, al posto del cancello compare la chat.
 *
 * Il titolo della scheda lo danno le due rotte, nel formato delle pagine del gioco («Chiedi alle regole · {gioco} ·
 * MeepleAI»): il layout di `/library/[gameId]` e la pagina del gioco privato. Qui non se ne mette un secondo, che
 * vincerebbe sul loro.
 */

import type { JSX } from 'react';

import { useQueryClient } from '@tanstack/react-query';

import {
  askRulesAction,
  pageRulesStatus,
  type GamePageModel,
} from '@/components/features/game-page/game-page-model';
import { GameTintScope } from '@/components/ui/game-tint';
import { useGameRulesStatus } from '@/hooks/queries/useGameRulesStatus';
import { libraryKeys } from '@/hooks/queries/useLibrary';
import type { ThreadSelection } from '@/lib/chat/game-chat-href';

import { ChatTopBar } from './ChatTopBar';
import { GameChat } from './GameChat';
import { GAME_CHAT_PAGE, GameChatSkeleton } from './GameChatSkeleton';
import { RulesGate, rulesGateSubtitle } from './RulesGate';
import { ThreadMenu } from './ThreadMenu';

export interface GameChatPageProps {
  readonly model: GamePageModel;
  /** La conversazione che chiede l'indirizzo (`threadSelectionFromParams`). */
  readonly selection: ThreadSelection;
  /** L'indirizzo non dice più la conversazione aperta: la rotta lo ripulisce. */
  readonly onAddressConsumed: () => void;
}

export function GameChatPage({
  model,
  selection,
  onAddressConsumed,
}: GameChatPageProps): JSX.Element {
  const queryClient = useQueryClient();
  const rules = useGameRulesStatus(model.id);

  if (rules.isLoading) return <GameChatSkeleton />;

  const action = askRulesAction(pageRulesStatus(rules.status, model.ownership));
  if (action === 'chat') {
    return (
      <GameChat
        game={model}
        initialSelection={selection}
        onAddressConsumed={onAddressConsumed}
        onAccessChanged={rules.refetch}
      />
    );
  }

  const handleDeclared = (): void => {
    rules.refetch();
    void queryClient.invalidateQueries({ queryKey: libraryKeys.gameDetail(model.id) });
  };

  return (
    <GameTintScope tint={model.tint} className={GAME_CHAT_PAGE}>
      <ChatTopBar
        game={model}
        subtitle={rulesGateSubtitle(action)}
        menu={<ThreadMenu actions={null} />}
      />
      <RulesGate game={model} action={action} onDeclared={handleDeclared} />
    </GameTintScope>
  );
}
