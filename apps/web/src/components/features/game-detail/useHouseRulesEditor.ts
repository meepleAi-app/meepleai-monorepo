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
 * della regola nuova lo riportano sul pulsante che l'aveva aperto, se la resa lo registra con `addButtonRef`. E la
 * conferma dell'eliminazione, se la resa le passa `onConfirmDeleteCloseAutoFocus`: il dialogo di Radix rende il fuoco
 * solo a un suo `DialogTrigger`, che `ConfirmModal` non ha, quindi cadeva sul corpo. Annullata, il fuoco torna
 * sull'Elimina di quella regola (`deleteButtonRef`); confermata, la riga se ne andrà, e il fuoco va sulla Modifica
 * della regola che segue, o di quella prima se era l'ultima, o su «Aggiungi» se non ne resta nessuna.
 *
 * Una regola nuova che il server rifiuta torna nel modulo, col suo testo, se `onAdd` restituisce la promessa della
 * scrittura: il modulo si chiude subito, e si riapre se la promessa fallisce (salvo che si stia già scrivendo un'altra
 * regola). Allo stesso modo una modifica rifiutata torna in modifica col testo rifiutato, se `onUpdate` restituisce la
 * promessa (#5419), salvo che nel frattempo si stia modificando un'altra regola. Dirlo all'utente è di chi chiama,
 * come le mutazioni: `useHouseRuleWrites` lo fa per le due rese.
 */

'use client';

import { useCallback, useEffect, useRef, useState } from 'react';

import type { HouseRuleDto } from '@/lib/api/clients/agentMemoryClient';

export interface HouseRulesEditorCallbacks {
  /** Con la promessa della scrittura, una regola rifiutata torna nel modulo. */
  readonly onAdd: (description: string) => void | Promise<unknown>;
  /** Con la promessa della scrittura, una modifica rifiutata torna in modifica col suo testo (#5419). */
  readonly onUpdate: (ruleId: string, description: string) => void | Promise<unknown>;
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
  /** Il pulsante Elimina di una regola, per riportarci il fuoco quando la conferma si annulla. */
  readonly deleteButtonRef: (ruleId: string) => (button: HTMLButtonElement | null) => void;
  /** Dove va il fuoco quando il dialogo della conferma si chiude (`onCloseAutoFocus` di `ConfirmModal`). */
  readonly onConfirmDeleteCloseAutoFocus: (event: Event) => void;
}

export function useHouseRulesEditor({
  onAdd,
  onUpdate,
  onDelete,
}: HouseRulesEditorCallbacks): HouseRulesEditor {
  const [addOpen, setAddOpen] = useState(false);
  const [addValue, setAddValue] = useState('');
  // One state, so that a refused edit can come back only if no other edit was opened meanwhile (#5419).
  const [edit, setEdit] = useState<{ readonly ruleId: string; readonly value: string } | null>(
    null
  );
  const editingId = edit?.ruleId ?? null;
  const editValue = edit?.value ?? '';
  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null);

  const editButtons = useRef(new Map<string, HTMLButtonElement>());
  const [focusEditOf, setFocusEditOf] = useState<string | null>(null);
  useEffect(() => {
    if (focusEditOf === null) return;
    editButtons.current.get(focusEditOf)?.focus();
    setFocusEditOf(null);
  }, [focusEditOf]);

  const deleteButtons = useRef(new Map<string, HTMLButtonElement>());
  /**
   * Dove va il fuoco quando il dialogo dell'ultima conferma si chiude: l'Elimina della regola, se annullata; se
   * confermata, la Modifica della regola vicina (`null`: nessuna, «Aggiungi»), scelta mentre l'elenco è ancora intero.
   */
  const closedDelete = useRef<
    | { readonly deleted: false; readonly ruleId: string }
    | { readonly deleted: true; readonly neighbourId: string | null }
    | null
  >(null);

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
    const description = trimmedAdd;
    const written = onAdd(description);
    closeAdd();
    if (written instanceof Promise) {
      // Refused: the rule comes back in the form, unless another one is being written there.
      void written.catch(() => {
        setAddValue(current => (current.trim().length > 0 ? current : description));
        setAddOpen(true);
      });
    }
  }

  function startEdit(rule: HouseRuleDto): void {
    setEdit({ ruleId: rule.id, value: rule.description });
  }

  const setEditValue = useCallback((value: string) => {
    setEdit(current => (current === null ? current : { ...current, value }));
  }, []);

  function closeEdit(): void {
    setFocusEditOf(editingId);
    setEdit(null);
  }

  function submitEdit(): void {
    if (editingId == null || !canSubmitEdit) return;
    const refused = { ruleId: editingId, value: trimmedEdit };
    const written = onUpdate(refused.ruleId, refused.value);
    closeEdit();
    if (written instanceof Promise) {
      // Refused: the edit comes back with its text, unless another rule is being edited meanwhile.
      void written.catch(() => {
        setEdit(current => current ?? refused);
      });
    }
  }

  /** The rule whose Modifica follows the deleted one's row, or precedes it if that was the last; null: no other. */
  function neighbourOf(ruleId: string): string | null {
    const deleted = deleteButtons.current.get(ruleId);
    if (!deleted) return null;
    const follows = (a: Node, b: Node) =>
      (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0;
    const edits = [...editButtons.current.entries()]
      .filter(([id]) => id !== ruleId)
      .sort(([, a], [, b]) => (follows(a, b) ? -1 : 1));
    return (edits.find(([, button]) => follows(deleted, button)) ?? edits.at(-1))?.[0] ?? null;
  }

  function confirmDelete(): void {
    if (confirmDeleteId == null) return;
    // Chosen now: the deleted row may be gone, read again, when the dialog has closed.
    closedDelete.current = { deleted: true, neighbourId: neighbourOf(confirmDeleteId) };
    onDelete(confirmDeleteId);
    setConfirmDeleteId(null);
  }

  function cancelDelete(): void {
    if (confirmDeleteId != null) closedDelete.current = { deleted: false, ruleId: confirmDeleteId };
    setConfirmDeleteId(null);
  }

  function onConfirmDeleteCloseAutoFocus(event: Event): void {
    const closed = closedDelete.current;
    closedDelete.current = null;
    if (!closed) return;
    const target = closed.deleted
      ? closed.neighbourId === null
        ? addButton.current
        : editButtons.current.get(closed.neighbourId)
      : deleteButtons.current.get(closed.ruleId);
    if (!target) return;
    event.preventDefault();
    target.focus();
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

  const deleteButtonRef = useCallback(
    (ruleId: string) => (button: HTMLButtonElement | null) => {
      if (button) deleteButtons.current.set(ruleId, button);
      else deleteButtons.current.delete(ruleId);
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
    cancelDelete,
    deleteButtonRef,
    onConfirmDeleteCloseAutoFocus,
  };
}
