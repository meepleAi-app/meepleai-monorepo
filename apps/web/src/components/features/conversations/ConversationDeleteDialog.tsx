'use client';

/**
 * #5367 (tappa 3 di #5297): la conferma «Cancellare «…»?», condivisa dalla chat (il menu della testata) e da «Le tue
 * conversazioni» (il menu di una riga). Mockup approvato: `admin-mockups/design_files/page-game-chat.html`, la
 * conferma della cancellazione.
 *
 * La cancellazione è definitiva (il server non tiene niente): la finestra lo dice, e il fuoco parte da «Annulla», la
 * scelta che non perde niente. Durante la richiesta la finestra resta aperta e i due pulsanti sono spenti. Se fallisce
 * resta aperta e dice di riprovare.
 */

import { useEffect, useRef, useState, type JSX } from 'react';

import { Button } from '@/components/ui/primitives/button';
import { useDeleteConversation } from '@/hooks/queries/useConversationMutations';

import { ConversationDialogShell } from './ConversationDialogShell';

export interface ConversationDeleteDialogProps {
  readonly open: boolean;
  readonly onOpenChange: (open: boolean) => void;
  readonly threadId: string;
  /** Il titolo della conversazione (`conversationTitle`), com'è scritto nella domanda. */
  readonly title: string;
  /** Il nome del gioco, per dire di cosa parlava la conversazione. */
  readonly gameName: string;
  /** Cancellata: la finestra si è già chiusa. */
  readonly onDeleted?: () => void;
  /** Dove torna il fuoco quando la finestra si chiude (`ConversationDialogShell`). */
  readonly returnFocus?: () => HTMLElement | null;
}

const DELETE_ERROR = 'Non è stato possibile cancellare la conversazione. Riprova.';

export function ConversationDeleteDialog({
  open,
  onOpenChange,
  threadId,
  title,
  gameName,
  onDeleted,
  returnFocus,
}: ConversationDeleteDialogProps): JSX.Element {
  const remove = useDeleteConversation();

  // The callbacks of `mutate` do not run if this dialog unmounts before the answer: a host that went away is not told.
  const confirm = (onError: () => void): void => {
    remove.mutate(
      { threadId },
      {
        onSuccess: () => {
          onOpenChange(false);
          onDeleted?.();
        },
        onError,
      }
    );
  };

  return (
    <ConversationDialogShell
      open={open}
      onOpenChange={onOpenChange}
      locked={remove.isPending}
      title={`Cancellare «${title}»?`}
      description={`La conversazione su ${gameName} sparisce, con tutte le risposte. Non si può annullare.`}
      returnFocus={returnFocus}
    >
      <DeleteActions
        pending={remove.isPending}
        onCancel={() => onOpenChange(false)}
        onConfirm={confirm}
      />
    </ConversationDialogShell>
  );
}

interface DeleteActionsProps {
  readonly pending: boolean;
  readonly onCancel: () => void;
  readonly onConfirm: (onError: () => void) => void;
}

/** Lives only while the dialog is open: the error starts again at every opening. */
function DeleteActions({ pending, onCancel, onConfirm }: DeleteActionsProps): JSX.Element {
  const [failed, setFailed] = useState(false);
  const cancelRef = useRef<HTMLButtonElement>(null);

  // Both buttons are disabled while the request is out, and a disabled control drops the focus: once the refusal has
  // enabled them again the focus goes back to the safe choice.
  useEffect(() => {
    if (failed && !pending) cancelRef.current?.focus();
  }, [failed, pending]);

  const confirm = (): void => {
    if (pending) return;
    setFailed(false);
    onConfirm(() => setFailed(true));
  };

  return (
    <>
      {failed ? (
        <div
          role="alert"
          className="mt-3 rounded-xl border border-destructive/40 bg-destructive/10 p-3 text-sm"
        >
          {DELETE_ERROR}
        </div>
      ) : null}
      <div className="mt-4 flex gap-2 lg:justify-end">
        {/* The safe choice takes the focus: Enter on a window just opened must not delete. */}
        <Button
          ref={cancelRef}
          type="button"
          variant="outline"
          className="flex-1 lg:flex-none"
          autoFocus
          disabled={pending}
          onClick={onCancel}
        >
          Annulla
        </Button>
        <Button
          type="button"
          variant="destructive"
          className="flex-1 lg:flex-none"
          disabled={pending}
          aria-busy={pending}
          onClick={confirm}
        >
          Cancella
        </Button>
      </div>
    </>
  );
}
