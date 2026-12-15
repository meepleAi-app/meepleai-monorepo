/**
 * RulesGate — la chat che non si apre su regole non pronte (#5367, tappa 3 di #5297).
 *
 * La pagina legge lo stato delle regole quando si apre (`useGameRulesStatus`, `askRulesAction`) e, su un rifiuto, non
 * monta la chat: monta questo, che dice perché e cosa fare con le parole che «Chiedi alle regole» ha già nella pagina del
 * gioco. Il campo della domanda non c'è finché le regole non sono pronte. La testata e il menu «⋯» restano, e li compone
 * la pagina, col sottotitolo di `rulesGateSubtitle`: questo è solo il corpo.
 *
 * Uno stato per azione (`AskRulesAction` meno `chat`):
 * - `wait`: le regole sono in preparazione. Lo stato si rilegge da solo e, pronte le regole, al posto dell'avviso compare
 *   la chat: per questo è un `role="status"`. Non promette una notifica, che arriva solo a chi ha caricato il PDF.
 * - `upload`: senza manuale. «Carica PDF» porta alla pagina dei documenti del gioco del catalogo; un gioco privato non ne
 *   ha una (`links.upload` è null: il suo PDF si carica nella sezione dei documenti della sua pagina), e il pulsante
 *   porta alla pagina del gioco.
 * - `declare`: il possesso non è dichiarato (solo un gioco del catalogo nella libreria: `pageRulesStatus`). «Ho il gioco»
 *   apre la dichiarazione (`OwnershipDeclarationDialog`), e a dichiarazione riuscita chiama `onDeclared`: rileggere le
 *   regole e il dettaglio della libreria tocca alla pagina.
 * - `owners-only`: il gioco è nella lista dei desideri, dove il dominio rifiuta la dichiarazione. Dice solo il perché.
 *
 * Ogni stato ha «Torna al gioco». I pulsanti d'azione («Carica PDF» e «Ho il gioco») sono `variant="tint"`, quindi
 * vanno dentro lo scope della tinta del gioco, come il resto della pagina (`GameTintScope`).
 *
 * L'unico testid, `game-chat-rules-gate`, lo legge la spazzata degli spec e2e. Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html (state-06-rules-not-ready, `.gate`).
 */
'use client';

import { useState, type JSX } from 'react';

import Link from 'next/link';

import type {
  AskRulesAction,
  GamePageModel,
} from '@/components/features/game-page/game-page-model';
import { OwnershipDeclarationDialog } from '@/components/library/OwnershipDeclarationDialog';
import { Button } from '@/components/ui/primitives/button';
import { gamePageHref } from '@/lib/chat/game-chat-href';

/** Gli stati in cui la chat non si apre: ogni azione di «Chiedi alle regole» tranne la chat. */
type RulesGateAction = Exclude<AskRulesAction, 'chat'>;

/** Il sottotitolo della testata sotto il nome del gioco, mentre le regole non sono pronte. */
const SUBTITLES: Record<RulesGateAction, string> = {
  wait: 'Regole in preparazione',
  upload: 'Regole da caricare',
  declare: 'Dichiara di avere il gioco',
  'owners-only': 'Solo per chi ha il gioco',
};

/** Il sottotitolo che la testata della chat dice al posto del titolo della conversazione. */
export function rulesGateSubtitle(action: RulesGateAction): string {
  return SUBTITLES[action];
}

interface GateWords {
  /** Il segno sopra il titolo: decorativo, il titolo dice già tutto. */
  readonly icon: string;
  readonly title: string;
  readonly text: (gameTitle: string) => string;
}

const OWNERS_ONLY_TITLE = 'Le regole sono di chi ha il gioco';

const GATE_WORDS: Record<RulesGateAction, GateWords> = {
  wait: {
    icon: '⏳',
    title: 'Le regole sono in preparazione',
    text: () =>
      'Il PDF è arrivato e lo stiamo leggendo: quando è pronto potrai fare domande sulle regole.',
  },
  upload: {
    icon: '📄',
    title: 'Per fare domande servono le regole',
    text: () => "Carica il PDF del regolamento: quando l'abbiamo letto potrai fare domande.",
  },
  declare: {
    icon: '🔒',
    title: OWNERS_ONLY_TITLE,
    text: gameTitle =>
      `Conferma di possedere una copia di ${gameTitle} per fare domande sul regolamento.`,
  },
  'owners-only': {
    icon: '🔒',
    title: OWNERS_ONLY_TITLE,
    text: () =>
      'Questo gioco è nella tua lista dei desideri: quando sarà tuo, dichiara di possederlo per fare domande sulle regole.',
  },
};

/** I pulsanti del mockup (`.btn`): 48 px, larghi come il testo che li precede, e non oltre 260 px. */
const BUTTON_CLASS = 'w-full max-w-[260px] text-base';

/** «Torna al gioco» (`.btn.ghost`): senza fondo, col bordo forte del tema. */
const BACK_CLASS = `${BUTTON_CLASS} border-2 border-border-strong`;

export interface RulesGateProps {
  readonly game: Pick<GamePageModel, 'kind' | 'id' | 'title' | 'links'>;
  readonly action: RulesGateAction;
  /** Il possesso è stato dichiarato: la pagina rilegge lo stato delle regole. */
  readonly onDeclared: () => void;
}

export function RulesGate({ game, action, onDeclared }: RulesGateProps): JSX.Element {
  const [declareOpen, setDeclareOpen] = useState(false);
  // Il titolo è quello che il modello della pagina ha già deciso (`GamePageModel.title`), non un nome grezzo del DTO.
  const { title } = game;
  const words = GATE_WORDS[action];
  const gameHref = gamePageHref({ kind: game.kind, id: game.id });

  return (
    <div
      data-testid="game-chat-rules-gate"
      // Lo stato in preparazione si rilegge da solo: quando le regole sono pronte, qui compare la chat.
      role={action === 'wait' ? 'status' : undefined}
      className="flex flex-1 flex-col items-center justify-center gap-2 px-5 py-6 text-center"
    >
      <div
        aria-hidden="true"
        className="mb-2 flex h-16 w-16 items-center justify-center rounded-full bg-muted text-[28px]"
      >
        {words.icon}
      </div>
      <h2 className="text-lg font-extrabold">{words.title}</h2>
      <p className="mb-3 max-w-[260px] text-base text-muted-foreground">{words.text(title)}</p>

      {action === 'upload' ? (
        <Button asChild variant="tint" size="lg" className={BUTTON_CLASS}>
          <Link href={game.links.upload ?? gameHref}>Carica PDF</Link>
        </Button>
      ) : null}

      {action === 'declare' ? (
        <>
          <Button
            type="button"
            variant="tint"
            size="lg"
            className={BUTTON_CLASS}
            onClick={() => setDeclareOpen(true)}
          >
            Ho il gioco
          </Button>
          <OwnershipDeclarationDialog
            gameId={game.id}
            gameName={title}
            open={declareOpen}
            onOpenChange={setDeclareOpen}
            onOwnershipDeclared={() => onDeclared()}
          />
        </>
      ) : null}

      <Button asChild variant="ghost" size="lg" className={BACK_CLASS}>
        <Link href={gameHref}>Torna al gioco</Link>
      </Button>
    </div>
  );
}
