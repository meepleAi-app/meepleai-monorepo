/**
 * #5305 (tappa 1 di #5297): la fascia in alto della pagina del gioco, nella tinta del gioco, con i due
 * pulsanti grandi. Mockup approvato: `admin-mockups/design_files/primitive-game-band.html`.
 *
 * Su telefono è centrata (copertina, titolo, dati, stato delle regole, poi i pulsanti uno sotto
 * l'altro); da `lg` in su è in orizzontale, con i pulsanti a destra. La tinta viene dal server: il
 * componente la mette in `data-tint` e usa solo le utility della tinta. La copertina passa da `SafeImg`
 * (nessuna immagine da un host bloccato nel browser, ADR-059 §5); senza copertina, un segnaposto.
 *
 * La pagina del gioco che la monta è della tappa 2 (#5315), che le dà anche gli stati delle regole
 * (`PageRulesStatus`): pronte, in preparazione, da caricare, da dichiarare, e solo di chi ha il gioco (un gioco nella
 * lista dei desideri, da cui il possesso non si dichiara). Finché lo stato non è noto la pastiglia non c'è; i due
 * pulsanti ci sono sempre.
 */
import type { JSX, Ref } from 'react';

import { SafeImg } from '@/components/ui/data-display/safe-img';
import { GameTintScope } from '@/components/ui/game-tint';
import { Button } from '@/components/ui/primitives/button';
import type { PageRulesStatus } from '@/lib/games/game-rules-status';
import type { GameTint } from '@/lib/games/game-tint';
import { cn } from '@/lib/utils';

/**
 * La pastiglia dello stato delle regole (mockup `page-game-and-who-plays.html`, stati `default`, `rules-missing`,
 * `rules-locked`). Il pallino è solo un segno: pieno nel verde del successo quando le regole sono pronte, altrimenti
 * un cerchio nel colore del testo (che supera AA su ogni tinta, `game-tints-contrast.test.ts`), tratteggiato mentre il
 * PDF è in lavorazione. Lo stato lo dice il testo.
 */
const RULES_PILL: Record<PageRulesStatus, { readonly label: string; readonly dot: string }> = {
  ready: { label: 'Regole pronte', dot: 'bg-[hsl(var(--c-success))]' },
  processing: {
    label: 'Regole in preparazione',
    dot: 'border-[1.5px] border-dashed border-current',
  },
  missing: { label: 'Regole da caricare', dot: 'border-[1.5px] border-current' },
  locked: { label: 'Regole: dichiara di avere il gioco', dot: 'border-[1.5px] border-current' },
  // Locked too, but nothing to declare from here: a fact, not an instruction the page would then refuse.
  'owners-only': {
    label: 'Regole: solo per chi ha il gioco',
    dot: 'border-[1.5px] border-current',
  },
};

export interface GameBandProps {
  readonly tint: GameTint | null | undefined;
  readonly title: string;
  /** Giocatori, durata… già composti, per esempio «1–5 giocatori · 40–70 min». */
  readonly meta?: string;
  /** La copertina dal nostro storage; `null` o assente: il segnaposto. */
  readonly coverUrl?: string | null;
  /**
   * Lo stato delle regole per chi guarda (`useGameRulesStatus`, poi `pageRulesStatus`): lo dice la pastiglia sotto il
   * titolo. Assente finché la prima lettura non arriva, o quando è fallita per un motivo che non è il 404: nessuno degli
   * stati è vero, quindi nessuna pastiglia, ma il suo posto resta (vuoto e nascosto) perché i pulsanti non saltino.
   */
  readonly rules?: PageRulesStatus;
  readonly onPlay: () => void;
  readonly onAsk: () => void;
  /** Il pulsante «Gioca adesso», per chi deve riportarci il fuoco (il foglio aperto all'arrivo sulla pagina). */
  readonly playButtonRef?: Ref<HTMLButtonElement>;
  readonly className?: string;
}

export function GameBand({
  tint,
  title,
  meta,
  coverUrl,
  rules,
  onPlay,
  onAsk,
  playButtonRef,
  className,
}: GameBandProps): JSX.Element {
  const placeholder = (
    <span
      data-testid="game-band-cover-placeholder"
      aria-hidden="true"
      className="flex h-full w-full items-center justify-center bg-tint-chip text-4xl"
    >
      🎲
    </span>
  );

  return (
    <GameTintScope
      tint={tint}
      as="header"
      aria-label={title}
      className={cn(
        'bg-tint text-tint-fg',
        'flex flex-col items-center gap-2 px-4 pb-5 pt-4 text-center',
        'lg:grid lg:grid-cols-[168px_1fr_300px] lg:items-center lg:gap-6 lg:px-8 lg:py-6 lg:text-left',
        className
      )}
    >
      <div className="h-28 w-28 shrink-0 overflow-hidden rounded-[18px] border-[3px] border-[var(--tint-ring)] shadow-[0_8px_18px_rgba(0,0,0,0.28)] lg:h-[168px] lg:w-[168px]">
        {coverUrl ? (
          <SafeImg
            src={coverUrl}
            alt={title}
            className="h-full w-full object-cover"
            fallback={placeholder}
          />
        ) : (
          placeholder
        )}
      </div>

      <div className="flex min-w-0 flex-col items-center gap-1 lg:items-start">
        <h1 className="text-[22px] font-extrabold leading-tight lg:text-[34px]">{title}</h1>
        {meta ? <p className="text-sm">{meta}</p> : null}
        {/*
          La pastiglia è una regione `status` (WCAG 4.1.3): mentre il PDF è in lavorazione lo stato si rilegge da solo, e
          il passaggio da «in preparazione» a «pronte» va annunciato. Da uno stato all'altro resta lo stesso nodo. Con le
          chiavi diverse da quella del segnaposto, il primo stato noto monta una regione nuova: è il suo contenuto
          iniziale, non un cambio, e in genere un lettore di schermo non lo legge all'apertura della pagina.
          Il segnaposto è alto quanto la pastiglia: `text-xs` (riga di 1rem) più `py-0.5`, cioè `h-5`.
        */}
        {rules ? (
          <span
            key="rules"
            role="status"
            className="mt-1 inline-flex items-center gap-1.5 rounded-full bg-tint-chip px-2.5 py-0.5 text-xs font-bold"
          >
            <span
              data-testid="game-band-rules-dot"
              aria-hidden="true"
              className={cn('h-2 w-2 rounded-full', RULES_PILL[rules].dot)}
            />
            {RULES_PILL[rules].label}
          </span>
        ) : (
          <span
            key="rules-pending"
            data-testid="game-band-rules-pending"
            aria-hidden="true"
            className="mt-1 h-5"
          />
        )}
      </div>

      <div className="mt-2 flex w-full flex-col gap-3 lg:mt-0">
        <Button ref={playButtonRef} variant="tint" size="xl" className="w-full" onClick={onPlay}>
          <span aria-hidden="true">▶</span> Gioca adesso
        </Button>
        <Button variant="tint-secondary" size="xl" className="w-full" onClick={onAsk}>
          <span aria-hidden="true">💬</span> Chiedi alle regole
        </Button>
      </div>
    </GameTintScope>
  );
}
