/**
 * #5315 (tappa 2 di #5297): la voce del punteggio del foglio «Chi gioca?». Chiusa dice le voci in una riga
 * («Punteggio Punti ›»); aperta le mostra come elenco da modificare, nome e unità, con «+ Aggiungi una voce». Mockup
 * approvato: `admin-mockups/design_files/page-game-and-who-plays.html`, stati state-05-sheet e
 * state-06-sheet-scoring-open.
 *
 * Il punteggio si sceglie qui e non si cambia più dalla pagina della partita (non c'è un comando per farlo): per questo
 * il foglio manda sempre le voci, anche quando nessuno le ha toccate.
 */

import { useId, useLayoutEffect, useRef, type JSX } from 'react';

import { cn } from '@/lib/utils';

import { MAX_SCORING_DIMENSIONS, type ScoringDimension, type ScoringError } from './who-plays';

const SCORING_ERROR_TEXT: Record<ScoringError, string> = {
  none: 'Serve almeno una voce.',
  'too-many': `Al massimo ${MAX_SCORING_DIMENSIONS} voci.`,
  'empty-name': 'Ogni voce ha bisogno di un nome.',
  'too-long': 'Il nome di una voce può avere al massimo 50 caratteri.',
  duplicate: 'Due voci hanno lo stesso nome.',
};

/** L'unità di una voce aggiunta a mano. */
const NEW_DIMENSION_UNIT = 'pts';

const FIELD =
  'h-9 w-full min-w-0 rounded-md border border-input bg-card px-2 text-sm text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring';

export interface WhoPlaysScoringProps {
  readonly dimensions: readonly ScoringDimension[];
  readonly onChange: (dimensions: ScoringDimension[]) => void;
  readonly open: boolean;
  readonly onOpenChange: (open: boolean) => void;
  /** Le voci sono quelle del toolkit del gioco, non ancora toccate. */
  readonly fromToolkit: boolean;
  /** Il toolkit del gioco è ancora in lettura: le voci non sono quelle definitive. */
  readonly loading: boolean;
  /** La partita sta partendo con queste voci: non si cambiano più. */
  readonly disabled?: boolean;
  readonly error: ScoringError | null;
}

export function WhoPlaysScoring({
  dimensions,
  onChange,
  open,
  onOpenChange,
  fromToolkit,
  loading,
  disabled = false,
  error,
}: WhoPlaysScoringProps): JSX.Element {
  const listId = useId();
  const errorId = useId();
  const listRef = useRef<HTMLUListElement>(null);
  const summary = loading ? '…' : dimensions.map(d => d.name.trim()).join(', ');

  // After an entry is taken away the focus goes to the name of the entry now in its place (or of the last one), not
  // back to the top of the sheet, where Radix sends it when the focused ✕ leaves the DOM.
  const focusAfterRemoveRef = useRef<number | null>(null);
  useLayoutEffect(() => {
    const index = focusAfterRemoveRef.current;
    if (index === null) return;
    focusAfterRemoveRef.current = null;
    const names =
      listRef.current?.querySelectorAll<HTMLInputElement>('input[data-dimension-name]') ?? [];
    names[Math.min(index, names.length - 1)]?.focus();
  }, [dimensions]);

  const update = (index: number, patch: Partial<ScoringDimension>): void =>
    onChange(dimensions.map((d, i) => (i === index ? { ...d, ...patch } : d)));

  const remove = (index: number): void => {
    focusAfterRemoveRef.current = index;
    onChange(dimensions.filter((_, i) => i !== index));
  };

  return (
    <div className="mt-3">
      <div className={cn('rounded-xl border border-border bg-background', open && 'p-3')}>
        <button
          type="button"
          aria-expanded={open}
          aria-controls={listId}
          aria-describedby={error ? errorId : undefined}
          disabled={disabled}
          onClick={() => onOpenChange(!open)}
          className={cn(
            'flex w-full items-center justify-between gap-3 rounded-xl text-left text-sm font-bold',
            'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring disabled:opacity-60',
            !open && 'p-3'
          )}
        >
          <span className={cn(open && 'font-extrabold')}>Punteggio</span>
          {open ? (
            <span className="text-xs text-muted-foreground">
              {fromToolkit ? 'dal toolkit · ' : ''}chiudi <span aria-hidden="true">˄</span>
            </span>
          ) : (
            <span className="min-w-0 truncate text-muted-foreground">
              {summary} <span aria-hidden="true">›</span>
            </span>
          )}
        </button>

        {open ? (
          <div id={listId}>
            <ul ref={listRef} className="mt-1 flex flex-col gap-2">
              {dimensions.map((dimension, index) => (
                <li key={index} className="grid grid-cols-[1fr_72px_32px] items-center gap-2">
                  <input
                    type="text"
                    data-dimension-name=""
                    aria-label={`Nome della voce ${index + 1}`}
                    value={dimension.name}
                    disabled={disabled}
                    onChange={e => update(index, { name: e.target.value })}
                    className={FIELD}
                  />
                  <input
                    type="text"
                    aria-label={`Unità della voce ${index + 1}`}
                    value={dimension.unit}
                    disabled={disabled}
                    onChange={e => update(index, { unit: e.target.value })}
                    className={FIELD}
                  />
                  <button
                    type="button"
                    aria-label={`Togli la voce ${index + 1}`}
                    disabled={disabled || dimensions.length <= 1}
                    onClick={() => remove(index)}
                    className="flex h-8 w-8 items-center justify-center rounded-full border border-border text-sm font-extrabold text-muted-foreground disabled:opacity-40"
                  >
                    <span aria-hidden="true">✕</span>
                  </button>
                </li>
              ))}
            </ul>
            <button
              type="button"
              disabled={disabled || dimensions.length >= MAX_SCORING_DIMENSIONS}
              onClick={() => onChange([...dimensions, { name: '', unit: NEW_DIMENSION_UNIT }])}
              className="mt-2 text-sm font-extrabold text-foreground disabled:opacity-40"
            >
              + Aggiungi una voce
            </button>
          </div>
        ) : null}
      </div>

      {/* Sempre nel DOM, così un lettore di schermo annuncia il motivo quando compare. */}
      <p
        id={errorId}
        aria-live="polite"
        className={cn('text-sm font-semibold text-destructive-text', error && 'mt-2')}
      >
        {error ? SCORING_ERROR_TEXT[error] : null}
      </p>
    </div>
  );
}
