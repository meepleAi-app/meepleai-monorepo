/**
 * ChatComposer — il campo della domanda della chat del gioco (#5367, tappa 3 di #5297, D6 e D14).
 *
 * Una sola scatola: il campo di testo e, sotto, lo stile («Stile: Auto ▾»), il microfono e l'invio. Cinque stati, che
 * decide chi lo monta (`ComposerState`):
 *   - `ready`: si scrive, si detta, si invia;
 *   - `answering`: la risposta sta arrivando. L'invio diventa «Ferma la risposta» (D6) e il campo aspetta;
 *   - `finishing`: la risposta è completa ma lo stream non è chiuso (porta i follow-up): niente «Ferma», invio spento;
 *   - `quota`: le domande di oggi sono finite; il campo dice da quando si può chiedere di nuovo;
 *   - `unavailable`: la conversazione non si può usare (non si carica): tutto spento.
 *
 * La dettatura scrive nel campo e non invia mai, qualunque sia `autoSend` nelle preferenze: la domanda si legge prima
 * di mandarla. Il resto delle preferenze vocali (voce, velocità) non c'entra con una domanda.
 *
 * Mockup approvato: admin-mockups/design_files/page-game-chat.html (state-02/03, state-04, state-07).
 */
'use client';

import { useEffect, useRef, type KeyboardEvent, type ReactElement } from 'react';

import { ArrowUp, Square } from 'lucide-react';

import { VoiceMicButton } from '@/components/chat-unified/VoiceMicButton';
import { Button } from '@/components/ui/primitives/button';
import { useVoiceInput } from '@/hooks/useVoiceInput';
import type { AnswerIntent } from '@/lib/chat/answer-intent';
import { cn } from '@/lib/utils';
import { useVoicePreferencesStore } from '@/stores/voice/store';

import { AnswerStylePicker } from './AnswerStylePicker';

export type ComposerState = 'ready' | 'answering' | 'finishing' | 'quota' | 'unavailable';

export const QUESTION_MAX_LENGTH = 1000;

export interface ChatComposerProps {
  readonly value: string;
  readonly onChange: (value: string) => void;
  readonly onSend: (question: string) => void;
  readonly onStop: () => void;
  readonly state: ComposerState;
  /** Ora locale in cui riparte la quota, già formattata («01:00»). */
  readonly quotaResetsAt: string | null;
  readonly intent: AnswerIntent;
  readonly onIntentChange: (intent: AnswerIntent) => void;
  readonly intentPending: boolean;
}

/** Ciò che si detta va in coda a ciò che c'è già, con uno spazio, e non oltre il tetto del campo. */
function appendDictation(current: string, spoken: string): string {
  const text = spoken.trim();
  if (text === '') return current;
  const base = current.trimEnd();
  return (base === '' ? text : `${base} ${text}`).slice(0, QUESTION_MAX_LENGTH);
}

function placeholderFor(state: ComposerState, quotaResetsAt: string | null): string {
  if (state === 'answering') return 'Aspetta la risposta…';
  if (state === 'quota')
    return `Puoi chiedere di nuovo ${quotaResetsAt ? `dalle ${quotaResetsAt}` : 'più tardi'}`;
  return 'Chiedi una regola…';
}

/** Le cinque barre dell'onda del mockup. Pulsano solo se l'utente non ha chiesto meno movimento. */
const WAVE_HEIGHTS = ['h-2', 'h-4', 'h-[11px]', 'h-5', 'h-[9px]'] as const;

export function ChatComposer({
  value,
  onChange,
  onSend,
  onStop,
  state,
  quotaResetsAt,
  intent,
  onIntentChange,
  intentPending,
}: ChatComposerProps): ReactElement {
  const language = useVoicePreferencesStore(s => s.language);

  // L'ultimo testo del campo, anche fra due risultati vocali nello stesso istante, prima che il genitore ridisegni.
  const latestValue = useRef(value);
  latestValue.current = value;

  const {
    state: voiceState,
    interimText,
    startListening,
    stopListening,
    isSupported: isVoiceSupported,
  } = useVoiceInput({
    language,
    autoSend: false,
    onTranscript: spoken => {
      const next = appendDictation(latestValue.current, spoken);
      if (next === latestValue.current) return;
      latestValue.current = next;
      onChange(next);
    },
  });

  const ready = state === 'ready';
  const listening = voiceState === 'listening';
  // Dal permesso alla trascrizione la dettatura non ha finito di scrivere nel campo: una domanda partita adesso
  // perderebbe le ultime parole.
  const dictating = voiceState !== 'idle' && voiceState !== 'error';
  const question = value.trim();
  const canSend = ready && !dictating && question !== '';

  // Se la conversazione smette di essere pronta mentre si detta, il microfono si spegne con lei: da spento non si
  // potrebbe più fermare a mano.
  useEffect(() => {
    if (!ready && listening) stopListening();
  }, [ready, listening, stopListening]);

  const send = () => {
    if (canSend) onSend(question);
  };

  const handleKeyDown = (event: KeyboardEvent<HTMLTextAreaElement>) => {
    if (event.key !== 'Enter' || event.shiftKey) return;
    // Un Invio che conferma una composizione (IME) non è un invio della domanda; 229 è lo stesso segno in Safari.
    if (event.nativeEvent.isComposing || event.keyCode === 229) return;
    event.preventDefault();
    send();
  };

  const handleMicTap = () => {
    if (listening) stopListening();
    else if (voiceState === 'idle' || voiceState === 'error') startListening();
  };

  const heard = [value.trim(), interimText.trim()].filter(Boolean).join(' ');

  return (
    <div className="shrink-0 border-t border-border bg-card p-2">
      {/* Il contorno è l'unico segno del campo: almeno 3:1 sul fondo (WCAG 1.4.11). */}
      <div className="rounded-[20px] border border-muted-foreground bg-background px-1 pb-1 pt-0.5">
        {listening ? (
          <div className="flex min-h-11 items-center gap-2 px-2 text-base text-foreground">
            <span aria-hidden="true" className="inline-flex items-center gap-0.5">
              {WAVE_HEIGHTS.map((height, i) => (
                <i
                  key={i}
                  className={cn(
                    'block w-[3px] rounded-sm bg-muted-foreground motion-safe:animate-pulse',
                    height
                  )}
                  style={{ animationDelay: `${i * 120}ms` }}
                />
              ))}
            </span>
            <span className="min-w-0 break-words">{heard}</span>
          </div>
        ) : (
          <textarea
            aria-label="La tua domanda"
            placeholder={placeholderFor(state, quotaResetsAt)}
            rows={1}
            maxLength={QUESTION_MAX_LENGTH}
            value={value}
            disabled={!ready}
            onChange={event => onChange(event.target.value)}
            onKeyDown={handleKeyDown}
            className={cn(
              'block max-h-32 min-h-11 w-full resize-none bg-transparent px-2 py-[10px] text-base text-foreground',
              // Da spento il segnaposto resta leggibile: in `quota` è lui a dire quando si può chiedere di nuovo.
              'field-sizing-content outline-none placeholder:text-muted-foreground'
            )}
          />
        )}

        <div className="flex items-center gap-1">
          {listening ? (
            <span role="status" className="px-2 text-sm font-bold text-muted-foreground">
              Ti ascolto…
            </span>
          ) : (
            <AnswerStylePicker
              value={intent}
              onChange={onIntentChange}
              disabled={!ready || intentPending}
            />
          )}
          <span className="grow" />

          {isVoiceSupported && (
            <VoiceMicButton
              state={voiceState}
              onTap={handleMicTap}
              disabled={!ready}
              size="touch"
              className={cn(
                'border',
                listening ? 'border-foreground' : 'border-border-strong bg-card',
                ready && voiceState === 'idle' && 'text-foreground'
              )}
            />
          )}

          {state === 'answering' ? (
            <Button
              type="button"
              size="icon"
              className="rounded-full bg-foreground text-background"
              aria-label="Ferma la risposta"
              onClick={onStop}
            >
              <Square className="fill-current" aria-hidden="true" />
            </Button>
          ) : (
            <Button
              type="button"
              variant="tint"
              size="icon"
              className="rounded-full [&_svg]:size-5"
              aria-label="Invia la domanda"
              disabled={!canSend}
              onClick={send}
            >
              <ArrowUp aria-hidden="true" />
            </Button>
          )}
        </div>
      </div>
    </div>
  );
}
