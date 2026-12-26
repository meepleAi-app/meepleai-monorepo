/**
 * AnswerStylePicker — lo stile delle risposte di una conversazione (#5367, tappa 3 di #5297, D14).
 *
 * «Stile: Auto ▾» nel campo della domanda; aperto, un menu a tre scelte (Auto, Tutor, Risposta secca) ognuna con la sua
 * descrizione. Lo stile vale per la conversazione, non per la domanda: lo dice l'intestazione del menu. Il menu è quello
 * di Radix (`DropdownMenuRadioGroup`), quindi tasti freccia, Invio, Esc e il fuoco di ritorno sono già suoi.
 *
 * «Stile:» è attenuato a riposo. In hover e da aperto il fondo diventa `bg-muted`, e il testo prende il colore pieno,
 * che segnala lo stato. Attenuato lì, nel tema scuro, faceva 4,43:1, sotto il 4,5:1 di WCAG 1.4.3: era il token di
 * prima, schiarito da #5396 (ora 5,01:1). Come il riferimento premuto di `ManualReferenceButton`.
 *
 * Nel menu la descrizione di ogni voce è attenuata, e la voce col fuoco prende il fondo `accent`: lì la descrizione
 * passa a `accent-foreground`, come il nome (#5441).
 *
 * Mockup approvato: admin-mockups/design_files/page-game-chat.html (state-03-thread-controls).
 */
'use client';

import type { ReactElement } from 'react';

import { ChevronDown } from 'lucide-react';

import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuTrigger,
} from '@/components/ui/navigation/dropdown-menu';
import {
  ANSWER_INTENT_DESCRIPTIONS,
  ANSWER_INTENT_LABELS,
  ANSWER_INTENTS,
  intentOf,
  type AnswerIntent,
} from '@/lib/chat/answer-intent';

export interface AnswerStylePickerProps {
  readonly value: AnswerIntent;
  readonly onChange: (intent: AnswerIntent) => void;
  readonly disabled: boolean;
}

export function AnswerStylePicker({
  value,
  onChange,
  disabled,
}: AnswerStylePickerProps): ReactElement {
  const handleValueChange = (next: string) => {
    const intent = intentOf(next);
    // Radix richiama onValueChange anche su ciò che è già scelto: nessuna scrittura per niente.
    if (intent !== value) onChange(intent);
  };

  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        disabled={disabled}
        className="inline-flex min-h-11 items-center gap-1 rounded-full px-3 text-sm font-bold text-muted-foreground outline-none hover:bg-muted hover:text-foreground focus-visible:ring-2 focus-visible:ring-ring data-[state=open]:bg-muted data-[state=open]:text-foreground disabled:opacity-50"
      >
        Stile: <b className="font-extrabold text-foreground">{ANSWER_INTENT_LABELS[value]}</b>
        <ChevronDown className="size-4" aria-hidden="true" />
      </DropdownMenuTrigger>
      <DropdownMenuContent side="top" align="start" className="w-72 max-w-[calc(100vw-1rem)]">
        <DropdownMenuLabel className="text-muted-foreground">
          Stile delle risposte · vale per questa conversazione
        </DropdownMenuLabel>
        <DropdownMenuRadioGroup
          value={value}
          onValueChange={handleValueChange}
          aria-label="Stile delle risposte"
        >
          {ANSWER_INTENTS.map(intent => (
            <DropdownMenuRadioItem
              key={intent}
              value={intent}
              className="group min-h-11 items-start py-2 font-bold"
            >
              <span className="flex flex-col">
                <span>{ANSWER_INTENT_LABELS[intent]}</span>
                {/* #5441: la voce col fuoco (dal mouse o dalle frecce) prende `bg-accent text-accent-foreground`, e la
                    descrizione ha un colore suo: attenuata sull'accento faceva 1,22:1 nel chiaro e 1,54:1 nello scuro.
                    Segue la voce alla stessa condizione, il fuoco. */}
                <span className="text-sm font-semibold leading-snug text-muted-foreground group-focus:text-accent-foreground">
                  {ANSWER_INTENT_DESCRIPTIONS[intent]}
                </span>
              </span>
            </DropdownMenuRadioItem>
          ))}
        </DropdownMenuRadioGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
