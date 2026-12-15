'use client';

/**
 * #5367 (tappa 3 di #5297): la finestra «Rinomina la conversazione», condivisa dalla chat (il menu della testata) e da
 * «Le tue conversazioni» (il menu di una riga). Mockup approvato: `admin-mockups/design_files/page-game-chat.html`,
 * la rinomina dal menu, su telefono e su desktop.
 *
 * Il campo parte dal titolo di oggi. «Senza un titolo, vale la prima domanda»: un campo vuoto manda la prima domanda
 * (`titleToSave`), e se non c'è nemmeno quella «Salva» resta spento, perché il server rifiuta un titolo vuoto. «Salva»
 * è spento anche finché il titolo da salvare è quello di oggi, e durante la richiesta, che tiene aperta la finestra.
 * Se la richiesta fallisce la finestra resta aperta, col campo com'era, e dice di riprovare.
 */

import { useRef, useState, type FormEvent, type JSX } from 'react';

import type { GameTint } from '@/components/ui/game-tint';
import { Button } from '@/components/ui/primitives/button';
import { titleToSave, useRenameConversation } from '@/hooks/queries/useConversationMutations';

import { ConversationDialogShell } from './ConversationDialogShell';

export interface ConversationRenameDialogProps {
  readonly open: boolean;
  readonly onOpenChange: (open: boolean) => void;
  readonly threadId: string;
  /** Il titolo che la conversazione ha oggi (`conversationTitle`): da lì parte il campo. */
  readonly currentTitle: string;
  /** La prima domanda, per un campo vuoto; `null` se la conversazione non ne ha. */
  readonly firstQuestion: string | null;
  /** La tinta del gioco per «Salva»; assente: il pulsante della casa. */
  readonly tint?: GameTint | null;
  /** Salvato: il titolo che il server ha ricevuto. La finestra si è già chiusa. */
  readonly onRenamed?: (title: string) => void;
  /** Dove torna il fuoco quando la finestra si chiude (`ConversationDialogShell`). */
  readonly returnFocus?: () => HTMLElement | null;
}

const SAVE_ERROR = 'Non è stato possibile salvare il titolo. Riprova.';

export function ConversationRenameDialog({
  open,
  onOpenChange,
  threadId,
  currentTitle,
  firstQuestion,
  tint,
  onRenamed,
  returnFocus,
}: ConversationRenameDialogProps): JSX.Element {
  const rename = useRenameConversation();

  // The callbacks of `mutate` do not run if this dialog unmounts before the answer: a host that went away is not told.
  const save = (title: string, onError: () => void): void => {
    rename.mutate(
      { threadId, title, firstQuestion },
      {
        onSuccess: () => {
          onOpenChange(false);
          onRenamed?.(titleToSave(title, firstQuestion));
        },
        onError,
      }
    );
  };

  return (
    <ConversationDialogShell
      open={open}
      onOpenChange={onOpenChange}
      locked={rename.isPending}
      title="Rinomina la conversazione"
      description="Senza un titolo, vale la prima domanda."
      tint={tint}
      returnFocus={returnFocus}
    >
      <RenameForm
        currentTitle={currentTitle}
        firstQuestion={firstQuestion}
        tinted={!!tint}
        pending={rename.isPending}
        onCancel={() => onOpenChange(false)}
        onSave={save}
      />
    </ConversationDialogShell>
  );
}

interface RenameFormProps {
  readonly currentTitle: string;
  readonly firstQuestion: string | null;
  readonly tinted: boolean;
  readonly pending: boolean;
  readonly onCancel: () => void;
  readonly onSave: (title: string, onError: () => void) => void;
}

/** Lives only while the dialog is open: the field and the error start again at every opening. */
function RenameForm({
  currentTitle,
  firstQuestion,
  tinted,
  pending,
  onCancel,
  onSave,
}: RenameFormProps): JSX.Element {
  const [value, setValue] = useState(currentTitle);
  const [failed, setFailed] = useState(false);
  const fieldRef = useRef<HTMLInputElement>(null);

  const toSave = titleToSave(value, firstQuestion);
  // Compared after the same cleaning, so a first question over the limit is not «a change» the user never made.
  const canSave = toSave !== '' && toSave !== titleToSave(currentTitle, firstQuestion) && !pending;

  const submit = (event: FormEvent<HTMLFormElement>): void => {
    event.preventDefault();
    if (!canSave) return;
    setFailed(false);
    onSave(value, () => {
      setFailed(true);
      // «Salva» was disabled while the request was out, and a disabled control drops the focus: it goes back to the field.
      fieldRef.current?.focus();
    });
  };

  return (
    <form onSubmit={submit} noValidate>
      <input
        ref={fieldRef}
        type="text"
        aria-label="Titolo della conversazione"
        value={value}
        readOnly={pending}
        onChange={event => setValue(event.target.value)}
        className="mt-3 h-11 w-full rounded-xl border-2 border-foreground bg-background px-3 text-base text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring read-only:opacity-60"
      />
      {failed ? (
        <div
          role="alert"
          className="mt-3 rounded-xl border border-destructive/40 bg-destructive/10 p-3 text-sm"
        >
          {SAVE_ERROR}
        </div>
      ) : null}
      <div className="mt-4 flex gap-2 lg:justify-end">
        <Button
          type="button"
          variant="outline"
          className="flex-1 lg:flex-none"
          disabled={pending}
          onClick={onCancel}
        >
          Annulla
        </Button>
        <Button
          type="submit"
          variant={tinted ? 'tint' : 'default'}
          className="flex-1 lg:flex-none"
          disabled={!canSave}
          aria-busy={pending}
        >
          Salva
        </Button>
      </div>
    </form>
  );
}
