'use client';

/**
 * #5315 (tappa 2 di #5297): «Regole della casa» della pagina di un gioco del catalogo (mockup
 * `page-game-and-who-plays.html`, state-01-default), portate da `/games/[id]` (decisione 12 del piano): lo stesso
 * elenco (`GameDetailHouseRulesList`) sulla stessa memoria del gioco (`useGameMemory` di `lib/domain-hooks`), con le
 * stesse parole. Un gioco privato non ne ha: la pagina non monta la sezione.
 *
 * Un gioco senza memoria risponde 404: è un elenco vuoto, come su `/games/[id]`, non un guasto.
 *
 * In ogni stato è una regione «Regole della casa» con il titolo di secondo livello: in lettura e fallita l'involucro
 * delle sezioni, arrivata l'elenco stesso, che si dà il nome dal suo titolo. L'elenco porta la sua scheda, con il titolo
 * e «Aggiungi regola» dentro: è quello di `/games/[id]`, riusato com'è (decisione 12 del piano).
 */

import type { JSX } from 'react';

import { GameDetailHouseRulesList } from '@/components/features/game-detail/GameDetailHouseRulesList';
import type { GameDetailHouseRulesListLabels } from '@/components/features/game-detail/GameDetailHouseRulesList';
import { isNotFoundError } from '@/lib/api/core/errors';
import {
  useAddHouseRule,
  useGameMemory,
  useRemoveHouseRule,
  useUpdateHouseRule,
} from '@/lib/domain-hooks/useGameMemory';

import { GamePageSection, SectionError, SectionLoading } from './GamePageSection';

/** Le parole di `pages.gameDetail.houseRules` (it.json), quelle di `/games/[id]`; più il nome della casella in modifica. */
const LABELS: GameDetailHouseRulesListLabels = {
  title: 'Regole della casa',
  addCta: 'Aggiungi regola',
  addPlaceholder: 'Scrivi una regola della casa...',
  addSubmit: 'Aggiungi',
  editLabel: 'Modifica',
  editInputLabel: 'Testo della regola',
  editSubmit: 'Salva',
  cancel: 'Annulla',
  deleteLabel: 'Elimina',
  deleteConfirmTitle: 'Eliminare la regola?',
  deleteConfirmMessage: 'Questa regola della casa verrà eliminata definitivamente.',
  deleteConfirm: 'Elimina',
  empty: 'Nessuna regola della casa. Aggiungine una per personalizzare le regole del gioco.',
};

export interface HouseRulesSectionProps {
  /** L'id del gioco del catalogo. */
  readonly gameId: string;
}

export function HouseRulesSection({ gameId }: HouseRulesSectionProps): JSX.Element {
  const memory = useGameMemory(gameId);
  const addHouseRule = useAddHouseRule(gameId);
  const updateHouseRule = useUpdateHouseRule(gameId);
  const removeHouseRule = useRemoveHouseRule(gameId);

  const noMemoryYet = isNotFoundError(memory.error);

  if (memory.data === undefined && !noMemoryYet) {
    return (
      <GamePageSection title={LABELS.title} busy={!memory.isError}>
        {memory.isError ? (
          <SectionError>Non è stato possibile leggere le regole della casa.</SectionError>
        ) : (
          <SectionLoading />
        )}
      </GamePageSection>
    );
  }

  return (
    <GameDetailHouseRulesList
      titleAs="h2"
      rules={memory.data?.houseRules ?? []}
      labels={LABELS}
      onAdd={description => addHouseRule.mutate(description)}
      onUpdate={(ruleId, description) => updateHouseRule.mutate({ ruleId, description })}
      onDelete={ruleId => removeHouseRule.mutate(ruleId)}
    />
  );
}
