'use client';

/**
 * #5315 (tappa 2 di #5297): «Regole della casa» della pagina di un gioco del catalogo (mockup
 * `page-game-and-who-plays.html`, state-01-default: telefono chiaro, scuro e desktop), portate da `/games/[id]`
 * (decisione 12 del piano): le stesse azioni (`useHouseRulesEditor`, lo stato di `GameDetailHouseRulesList`) sulla
 * stessa memoria del gioco (`useGameMemory` di `lib/domain-hooks`), con le stesse parole. Un gioco privato non ne ha:
 * la pagina non monta la sezione.
 *
 * La resa è quella delle altre sezioni della pagina, non la scheda di `/games/[id]`: il titolo di secondo livello con
 * «Aggiungi ›» accanto, come «Nuova ›» e «Gestisci ›»; poi una scheda con una regola per riga, ciascuna con Modifica ed
 * Elimina, che dicono di quale regola sono (`aria-describedby`); vuota, la frase in grigio di ogni sezione vuota. Il
 * modulo della regola nuova è una scheda sopra l'elenco; Aggiungi e Annulla riportano il fuoco su «Aggiungi ›».
 *
 * Un gioco senza memoria risponde 404: `useGameMemory` lo dà come `null`, un elenco vuoto, non un guasto. Così la prima
 * regola, che crea la memoria, la fa rileggere senza riportare la sezione allo stato di lettura: l'elenco resta montato
 * e il fuoco resta su «Aggiungi ›».
 *
 * Il fuoco dopo la conferma dell'eliminazione: annullata, sull'Elimina di quella regola; confermata, sulla Modifica
 * della regola vicina, o su «Aggiungi ›» se non ne resta nessuna (`useHouseRulesEditor`). Una scrittura che il server
 * rifiuta lo dice con il suo motivo, il tetto di #5386 compreso (un avviso, `useHouseRuleWrites`); la regola nuova
 * rifiutata torna nel modulo col suo testo, e la modifica rifiutata torna in modifica (#5419).
 */

import { useId, type JSX } from 'react';

import { Pencil, Trash2 } from 'lucide-react';

import { HOUSE_RULE_MAX_LENGTH } from '@/components/features/game-detail/house-rule-errors';
import {
  useHouseRulesEditor,
  type HouseRulesEditorCallbacks,
} from '@/components/features/game-detail/useHouseRulesEditor';
import { useHouseRuleWrites } from '@/components/features/game-detail/useHouseRuleWrites';
import { ConfirmModal } from '@/components/ui/dialogs/confirm-modal';
import { Button } from '@/components/ui/primitives/button';
import { Textarea } from '@/components/ui/primitives/textarea';
import type { HouseRuleDto } from '@/lib/api/clients/agentMemoryClient';
import { useGameMemory } from '@/lib/domain-hooks/useGameMemory';

import {
  GamePageSection,
  SECTION_ACTION_CLASS,
  SectionCard,
  SectionError,
  SectionLoading,
} from './GamePageSection';

const TITLE = 'Regole della casa';

/** Le parole di `pages.gameDetail.houseRules` (it.json), quelle di `/games/[id]`; più i nomi delle caselle. */
const LABELS = {
  add: 'Aggiungi',
  addHidden: 'regola',
  addInputLabel: 'Nuova regola della casa',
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
  error: 'Non è stato possibile leggere le regole della casa.',
} as const;

/** Il testo di una regola: va a capo e spezza le parole lunghe, come in una scheda di sezione. */
const RULE_TEXT_CLASS = 'min-w-0 flex-1 whitespace-pre-line break-words text-foreground';

/** Modifica ed Elimina di una riga: un'icona in grigio, come il «›» delle righe delle altre sezioni. */
const ROW_ACTION_CLASS =
  'inline-flex h-8 w-8 shrink-0 items-center justify-center rounded-md text-muted-foreground hover:bg-background focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring';

export interface HouseRulesSectionProps {
  /** L'id del gioco del catalogo. */
  readonly gameId: string;
}

export function HouseRulesSection({ gameId }: HouseRulesSectionProps): JSX.Element {
  const memory = useGameMemory(gameId);
  const writes = useHouseRuleWrites(gameId);

  if (memory.data === undefined) {
    return (
      <GamePageSection title={TITLE} busy={!memory.isError}>
        {memory.isError ? <SectionError>{LABELS.error}</SectionError> : <SectionLoading />}
      </GamePageSection>
    );
  }

  return <HouseRulesList rules={memory.data?.houseRules ?? []} {...writes} />;
}

interface HouseRulesListProps extends HouseRulesEditorCallbacks {
  readonly rules: ReadonlyArray<HouseRuleDto>;
}

function HouseRulesList({ rules, onAdd, onUpdate, onDelete }: HouseRulesListProps): JSX.Element {
  const editor = useHouseRulesEditor({ onAdd, onUpdate, onDelete });
  const idPrefix = useId();
  const ruleTextId = (ruleId: string) => `${idPrefix}-rule-${ruleId}`;

  const addAction = editor.addOpen ? null : (
    <button
      type="button"
      ref={editor.addButtonRef}
      onClick={editor.openAdd}
      className={SECTION_ACTION_CLASS}
    >
      {LABELS.add} <span className="sr-only">{LABELS.addHidden}</span>
      <span aria-hidden="true">›</span>
    </button>
  );

  return (
    <GamePageSection title={TITLE} action={addAction}>
      {editor.addOpen ? (
        <SectionCard className="flex flex-col gap-2">
          <Textarea
            value={editor.addValue}
            onChange={event => editor.setAddValue(event.target.value)}
            aria-label={LABELS.addInputLabel}
            placeholder={LABELS.addPlaceholder}
            maxLength={HOUSE_RULE_MAX_LENGTH}
            autoFocus
          />
          <div className="flex items-center justify-end gap-2">
            <Button type="button" variant="outline" size="sm" onClick={editor.cancelAdd}>
              {LABELS.cancel}
            </Button>
            <Button
              type="button"
              size="sm"
              onClick={editor.submitAdd}
              disabled={!editor.canSubmitAdd}
            >
              {LABELS.addSubmit}
            </Button>
          </div>
        </SectionCard>
      ) : null}

      {rules.length > 0 ? (
        <SectionCard>
          <ul className="flex flex-col divide-y divide-border">
            {rules.map(rule => (
              <li key={rule.id} className="flex flex-col gap-2 py-2 first:pt-0 last:pb-0">
                {editor.editingId === rule.id ? (
                  <>
                    <Textarea
                      value={editor.editValue}
                      onChange={event => editor.setEditValue(event.target.value)}
                      aria-label={LABELS.editInputLabel}
                      maxLength={HOUSE_RULE_MAX_LENGTH}
                      autoFocus
                    />
                    <div className="flex items-center justify-end gap-2">
                      <Button type="button" variant="outline" size="sm" onClick={editor.cancelEdit}>
                        {LABELS.cancel}
                      </Button>
                      <Button
                        type="button"
                        size="sm"
                        onClick={editor.submitEdit}
                        disabled={!editor.canSubmitEdit}
                      >
                        {LABELS.editSubmit}
                      </Button>
                    </div>
                  </>
                ) : (
                  <div className="flex items-start gap-1">
                    <p id={ruleTextId(rule.id)} className={RULE_TEXT_CLASS}>
                      {rule.description}
                    </p>
                    <button
                      type="button"
                      ref={editor.editButtonRef(rule.id)}
                      onClick={() => editor.startEdit(rule)}
                      aria-label={LABELS.editLabel}
                      aria-describedby={ruleTextId(rule.id)}
                      className={`${ROW_ACTION_CLASS} -my-1 hover:text-foreground`}
                    >
                      <Pencil aria-hidden="true" className="h-4 w-4" />
                    </button>
                    <button
                      type="button"
                      ref={editor.deleteButtonRef(rule.id)}
                      onClick={() => editor.askDelete(rule.id)}
                      aria-label={LABELS.deleteLabel}
                      aria-describedby={ruleTextId(rule.id)}
                      className={`${ROW_ACTION_CLASS} -my-1 hover:text-destructive-text`}
                    >
                      <Trash2 aria-hidden="true" className="h-4 w-4" />
                    </button>
                  </div>
                )}
              </li>
            ))}
          </ul>
        </SectionCard>
      ) : editor.addOpen ? null : (
        <SectionCard>
          <p className="text-muted-foreground">{LABELS.empty}</p>
        </SectionCard>
      )}

      <ConfirmModal
        open={editor.confirmDeleteId !== null}
        title={LABELS.deleteConfirmTitle}
        message={LABELS.deleteConfirmMessage}
        confirmLabel={LABELS.deleteConfirm}
        cancelLabel={LABELS.cancel}
        variant="destructive"
        onConfirm={editor.confirmDelete}
        onCancel={editor.cancelDelete}
        onCloseAutoFocus={editor.onConfirmDeleteCloseAutoFocus}
      />
    </GamePageSection>
  );
}
