'use client';

/**
 * LiveSessionNotes — Wave D.2 Interactions sub-PR (Issue #750).
 *
 * Notes panel with append-only list and add-note form.
 *
 * Role variants:
 *   Spectator: read-only notes list, add-note form hidden entirely.
 *   Player+Host: full form (plain text-only note input).
 *
 * #3393 (finding C6): the private/shared visibility toggle and the "private"
 * badge were removed — the SP3 diary endpoint is text-only, so visibility was a
 * FE-only affordance promising a persistence behaviour the backend never had.
 *
 * Gate C: DIVERGES from MeepleCard — notes panel, not a card pattern.
 *
 * data-slot="live-session-notes" — required by unit tests.
 * data-viewer-role={viewerRole} — role variant assertion in unit tests.
 */

import { type ReactElement, useState } from 'react';

import { PlusCircle } from 'lucide-react';

import type { ParticipantRole } from '@/lib/session-live/participant-role';

// ─── Types ────────────────────────────────────────────────────────────────────

export interface NoteEntry {
  readonly id: string;
  /** The author's account id; `null` when the author deleted the account (#5515). */
  readonly authorId: string | null;
  readonly authorName: string;
  readonly content: string;
  readonly timestamp: string;
}

// ─── Labels ───────────────────────────────────────────────────────────────────

export interface LiveSessionNotesLabels {
  readonly title: string;
  readonly inputAriaLabel: string;
  readonly addAriaLabel: string;
  readonly emptyMessage: string;
}

// ─── Props ────────────────────────────────────────────────────────────────────

export interface LiveSessionNotesProps {
  readonly notes: ReadonlyArray<NoteEntry>;
  readonly viewerRole: ParticipantRole;
  /**
   * The viewer's account id: a note's `authorId` is an account id, not a seat id (#5640). Empty when there is no
   * signed-in user.
   */
  readonly viewerUserId: string;
  readonly onAddNote: (content: string) => void;
  readonly labels: LiveSessionNotesLabels;
  readonly className?: string;
}

// ─── Component ────────────────────────────────────────────────────────────────

export function LiveSessionNotes({
  notes,
  viewerRole,
  viewerUserId,
  onAddNote,
  labels,
  className,
}: LiveSessionNotesProps): ReactElement {
  const [inputValue, setInputValue] = useState('');

  const isSpectator = viewerRole === 'Spectator';

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    const trimmed = inputValue.trim();
    if (!trimmed) return;
    onAddNote(trimmed);
    setInputValue('');
  };

  return (
    <section
      data-slot="live-session-notes"
      data-viewer-role={viewerRole}
      aria-label={labels.title}
      className={`flex flex-col gap-3 ${className ?? ''}`}
    >
      <h3 className="shrink-0 text-xs font-semibold uppercase tracking-wider text-muted-foreground">
        {labels.title}
      </h3>

      {/* Notes list */}
      <div className="flex flex-col gap-2 overflow-y-auto">
        {notes.length === 0 ? (
          <p className="py-4 text-center text-sm text-muted-foreground">{labels.emptyMessage}</p>
        ) : (
          notes.map(note => {
            // #5640: account id against account id. A note whose author deleted the account (#5515) has
            // authorId null, which no viewer's id equals.
            const isOwn = note.authorId === viewerUserId;
            return (
              <article
                key={note.id}
                data-note-id={note.id}
                className="rounded-lg border border-border/40 bg-card p-3 text-sm"
              >
                <header className="mb-1 flex items-center gap-2">
                  <span
                    className={`text-xs font-medium ${isOwn ? 'text-foreground' : 'text-muted-foreground'}`}
                  >
                    {note.authorName}
                  </span>
                </header>
                <p className="text-foreground">{note.content}</p>
              </article>
            );
          })
        )}
      </div>

      {/* Add note form — hidden for Spectator */}
      {!isSpectator && (
        <form onSubmit={handleSubmit} className="flex shrink-0 flex-col gap-2">
          <div className="flex gap-2">
            <textarea
              value={inputValue}
              onChange={e => setInputValue(e.target.value)}
              aria-label={labels.inputAriaLabel}
              placeholder={labels.inputAriaLabel}
              rows={2}
              className="min-w-0 flex-1 resize-none rounded-lg border border-input
                bg-card px-3 py-2 text-sm text-foreground placeholder:text-muted-foreground
                focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            />
            <button
              type="submit"
              aria-label={labels.addAriaLabel}
              disabled={!inputValue.trim()}
              className="flex shrink-0 items-start justify-center rounded-lg border
                border-border/60 bg-card p-2 text-foreground
                transition-colors hover:bg-muted
                disabled:cursor-not-allowed disabled:opacity-40
                focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              <PlusCircle className="h-4 w-4" aria-hidden="true" />
            </button>
          </div>
        </form>
      )}
    </section>
  );
}
