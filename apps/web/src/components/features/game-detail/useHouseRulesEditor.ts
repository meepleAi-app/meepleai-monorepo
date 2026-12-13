/**
 * useHouseRulesEditor — #5315.
 *
 * Lo stato delle azioni sulle regole della casa (aggiunta, modifica in linea, eliminazione con conferma), senza la loro
 * resa. Lo usano le due rese delle regole della casa: la scheda di `/games/[id]` (`GameDetailHouseRulesList`) e la
 * sezione della pagina del gioco (`HouseRulesSection`), disegnata come le altre sezioni della pagina. I dati e le
 * mutazioni restano di chi chiama.
 *
 * Il fuoco. Salva e Annulla di una modifica smontano i pulsanti che lo tenevano: torna alla Modifica di quella regola,
 * appena la riga si ridisegna, invece di cadere sul corpo della pagina. Allo stesso modo Aggiungi e Annulla del modulo
 * della regola nuova lo riportano sul pulsante che l'aveva aperto, se la resa lo registra con `addButtonRef`.
 */

'use client';

import { useCallback, useEffect, useRef, useState } from 'react';

import type { HouseRuleDto } from '@/lib/api/clients/agentMemoryClient';

export interface HouseRulesEditorCallbacks {
  readonly onAdd: (description: string) => void;
  readonly onUpdate: (ruleId: string, description: string) => void;
  readonly onDelete: (ruleId: string) => void;
}

export interface HouseRulesEditor {
  /** Il modulo della regola nuova è aperto. */
  readonly addOpen: boolean;
  readonly addValue: string;
  /** Il testo della regola nuova, senza spazi ai lati, non è vuoto. */
  readonly canSubmitAdd: boolean;
  readonly openAdd: () => void;
  readonly setAddValue: (value: string) => void;
  readonly submitAdd: () => void;
  readonly cancelAdd: () => void;
  /** Il pulsante che apre il modulo, per riportarci il fuoco quando si chiude. */
  readonly addButtonRef: (button: HTMLButtonElement | null) => void;

  /** La regola in modifica; null: nessuna. */
  readonly editingId: string | null;
  readonly editValue: string;
  readonly canSubmitEdit: boolean;
  readonly startEdit: (rule: HouseRuleDto) => void;
  readonly setEditValue: (value: string) => void;
  readonly submitEdit: () => void;
  readonly cancelEdit: () => void;
  /** Il pulsante Modifica di una regola, per riportarci il fuoco alla fine della modifica. */
  readonly editButtonRef: (ruleId: string) => (button: HTMLButtonElement | null) => void;

  /** La regola di cui si chiede la conferma dell'eliminazione; null: nessuna. */
  readonly confirmDeleteId: string | null;
  readonly askDelete: (ruleId: string) => void;
  readonly confirmDelete: () => void;
  readonly cancelDelete: () => void;
}

export function useHouseRulesEditor({
  onAdd,
  onUpdate,
  onDelete,
}: HouseRulesEditorCallbacks): HouseRulesEditor {
  const [addOpen, setAddOpen] = useState(false);
  const [addValue, setAddValue] = useState('');
  const [editingId, setEditingId] = useState<string | null>(null);
  const [editValue, setEditValue] = useState('');
  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null);

  const editButtons = useRef(new Map<string, HTMLButtonElement>());
  const [focusEditOf, setFocusEditOf] = useState<string | null>(null);
  useEffect(() => {
    if (focusEditOf === null) return;
    editButtons.current.get(focusEditOf)?.focus();
    setFocusEditOf(null);
  }, [focusEditOf]);

  const addButton = useRef<HTMLButtonElement | null>(null);
  const [focusAdd, setFocusAdd] = useState(false);
  useEffect(() => {
    if (!focusAdd) return;
    addButton.current?.focus();
    setFocusAdd(false);
  }, [focusAdd]);

  const trimmedAdd = addValue.trim();
  const canSubmitAdd = trimmedAdd.length > 0;
  const trimmedEdit = editValue.trim();
  const canSubmitEdit = trimmedEdit.length > 0;

  function closeAdd(): void {
    setAddValue('');
    setAddOpen(false);
    setFocusAdd(true);
  }

  function submitAdd(): void {
    if (!canSubmitAdd) return;
    onAdd(trimmedAdd);
    closeAdd();
  }

  function startEdit(rule: HouseRuleDto): void {
    setEditingId(rule.id);
    setEditValue(rule.description);
  }

  function closeEdit(): void {
    setFocusEditOf(editingId);
    setEditingId(null);
    setEditValue('');
  }

  function submitEdit(): void {
    if (editingId == null || !canSubmitEdit) return;
    onUpdate(editingId, trimmedEdit);
    closeEdit();
  }

  function confirmDelete(): void {
    if (confirmDeleteId == null) return;
    onDelete(confirmDeleteId);
    setConfirmDeleteId(null);
  }

  const addButtonRef = useCallback((button: HTMLButtonElement | null) => {
    addButton.current = button;
  }, []);

  const editButtonRef = useCallback(
    (ruleId: string) => (button: HTMLButtonElement | null) => {
      if (button) editButtons.current.set(ruleId, button);
      else editButtons.current.delete(ruleId);
    },
    []
  );

  return {
    addOpen,
    addValue,
    canSubmitAdd,
    openAdd: () => setAddOpen(true),
    setAddValue,
    submitAdd,
    cancelAdd: closeAdd,
    addButtonRef,
    editingId,
    editValue,
    canSubmitEdit,
    startEdit,
    setEditValue,
    submitEdit,
    cancelEdit: closeEdit,
    editButtonRef,
    confirmDeleteId,
    askDelete: setConfirmDeleteId,
    confirmDelete,
    cancelDelete: () => setConfirmDeleteId(null),
  };
}
