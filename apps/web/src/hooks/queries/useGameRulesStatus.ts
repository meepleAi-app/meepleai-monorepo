/**
 * useGameRulesStatus — lo stato delle regole di un gioco per la pagina del gioco (#5315, tappa 2 di #5297).
 *
 * Legge `GET /api/v1/knowledge-base/{id}/status` (vale anche per l'id di un gioco privato, #4349) e lo interpreta con
 * la stessa regola del pannello della chat, `kbPanelStatus` (#5280): contano `indexedDocumentCount` e
 * `readinessErrorCode`, cioè ciò che le risposte leggono per questo utente (ADR-101), non lo stato dell'ultimo PDF.
 * Non `SharedGameDetail.hasKnowledgeBase` (#5288) né `useEmbeddingStatus.isReady`.
 *
 * Una query nuova invece di `useEmbeddingStatus`: la pagina ha più lettori dello stesso stato (la fascia, «Chiedi alle
 * regole», la sezione dei documenti) che leggono una sola risposta in cache, e un 404 non si ritenta e non si interroga
 * ogni due secondi finché la pagina resta aperta.
 *
 * Il 404 è `locked`: il server lo dà a chi non può leggere le regole (possesso non dichiarato, RAG regola 3). Ma oggi
 * non solo: `GetKnowledgeBaseStatusQueryHandler` risponde null, e la rotta 404, anche quando cattura un guasto (il
 * `catch` in fondo al gestore), con lo stesso corpo. Il client non distingue i due casi, quindi un guasto del server su
 * questa lettura si mostra come `locked`, e il polling si ferma finché `refetch` o una nuova apertura non rileggono.
 */

import { useCallback } from 'react';

import { useQuery } from '@tanstack/react-query';

import { kbPanelStatus } from '@/components/chat/panel/kbPanelStatus';
import { api } from '@/lib/api';
import { isNotFoundError } from '@/lib/api/core/errors';
import type { KnowledgeBaseStatus } from '@/lib/api/schemas/knowledge-base.schemas';
import type { GameRulesStatus } from '@/lib/games/game-rules-status';
import type { ChatKbStatus } from '@/lib/stores/chat-panel-store';

/** Ogni quanto si rilegge lo stato mentre un PDF è in lavorazione. */
export const GAME_RULES_POLL_MS = 5_000;

export const gameRulesStatusKeys = {
  all: ['gameRulesStatus'] as const,
  byGame: (gameId: string) => [...gameRulesStatusKeys.all, gameId] as const,
};

export interface UseGameRulesStatusResult {
  /**
   * Lo stato delle regole. `undefined` finché la prima lettura non è arrivata, o quando è fallita per un motivo che non
   * è il 404: nessuno dei quattro stati, e non va mostrato come «da caricare».
   */
  readonly status: GameRulesStatus | undefined;
  /** La prima lettura è in corso. */
  readonly isLoading: boolean;
  /** La lettura è fallita per un motivo che non è il 404 (che è `locked`). */
  readonly isError: boolean;
  /** Rilegge: dopo un caricamento o la dichiarazione di possesso. */
  readonly refetch: () => void;
}

/**
 * Dallo stato del pannello della chat ai quattro stati della pagina. `failed` diventa `missing`: per chi guarda la
 * pagina l'azione utile è la stessa, ricaricare il PDF. `unknown` e `loading` non sono stati delle regole.
 */
const FROM_PANEL: Partial<Record<ChatKbStatus, GameRulesStatus>> = {
  ready: 'ready',
  indexing: 'processing',
  'no-index': 'missing',
  failed: 'missing',
};

function panelStatusOf(data: KnowledgeBaseStatus): ChatKbStatus {
  return kbPanelStatus({ data, error: null, isNotFound: false });
}

/**
 * @param gameId - L'id del gioco, del catalogo o privato; `null` o vuoto: nessuna lettura.
 */
export function useGameRulesStatus(gameId: string | null | undefined): UseGameRulesStatusResult {
  const query = useQuery<KnowledgeBaseStatus, Error>({
    queryKey: gameRulesStatusKeys.byGame(gameId ?? ''),
    queryFn: async () => {
      const result = await api.knowledgeBase.getEmbeddingStatus(gameId ?? '');
      // The client answers null only on a 401: without a status there is nothing to show, and «loading» would never end.
      if (!result) throw new Error('Knowledge base status unavailable (401)');
      return result;
    },
    enabled: !!gameId,
    // A PDF uploaded or a possession declared on another page must show when the page opens again.
    staleTime: 0,
    refetchOnMount: true,
    // A 404 is read as an answer (access denied) and not asked again. The server also answers 404 when its handler
    // catches a fault (see above): that one is not retried either, since nothing here tells the two apart.
    retry: (failureCount, error) => !isNotFoundError(error) && failureCount < 1,
    refetchInterval: current => {
      const { data, error } = current.state;
      if (!data || isNotFoundError(error)) return false;
      return panelStatusOf(data) === 'indexing' ? GAME_RULES_POLL_MS : false;
    },
  });

  const { refetch: refetchQuery } = query;
  const refetch = useCallback(() => {
    void refetchQuery();
  }, [refetchQuery]);

  // The 404 first: after a read that succeeded, a 404 says the access is gone (or, today, a fault the server caught; see
  // above), and the status read before is not shown in its place.
  if (isNotFoundError(query.error)) {
    return { status: 'locked', isLoading: false, isError: false, refetch };
  }

  const status = query.data ? FROM_PANEL[panelStatusOf(query.data)] : undefined;
  return {
    status,
    isLoading: query.isLoading,
    isError: status === undefined && query.isError,
    refetch,
  };
}
