/**
 * ChatTopBar — la testata della chat del gioco (#5367, tappa 3 di #5297).
 *
 * Una barra compatta nella tinta del gioco: «‹» (la pagina del gioco), la miniatura, il nome del gioco con sotto il
 * titolo della conversazione, e il menu «⋯», che arriva come slot (`ThreadMenu`). È l'unico punto della chat dove il
 * colore del gioco riempie una superficie: il resto usa i token del tema. Uguale su telefono e su desktop.
 *
 * Il testo eredita `text-tint-fg` dalla testata, senza colore né opacità propri: la misura di contrasto
 * (`game-tints-contrast.test.ts`) è su quella coppia, e un testo attenuato su `bg-tint` non la rispetterebbe.
 * La miniatura passa da `SafeImg` (nessuna immagine di un host vietato nel browser, ADR-059 §5); senza copertina, un segnaposto.
 *
 * L'`h1` della pagina è il nome del gioco: la conversazione ne è il sottotitolo.
 *
 * Mockup approvato: admin-mockups/design_files/page-game-chat.html (`.ghead`).
 */
import type { JSX, ReactNode } from 'react';

import Link from 'next/link';

import type { GamePageModel } from '@/components/features/game-page/game-page-model';
import { SafeImg } from '@/components/ui/data-display/safe-img';
import { GameTintScope } from '@/components/ui/game-tint';
import { gamePageHref } from '@/lib/chat/game-chat-href';

export interface ChatTopBarProps {
  readonly game: Pick<GamePageModel, 'kind' | 'id' | 'title' | 'tint' | 'coverUrl'>;
  /** Il titolo della conversazione (`conversationTitle`). */
  readonly subtitle: string;
  /** Il menu «⋯» in fondo alla testata. */
  readonly menu: ReactNode;
}

export function ChatTopBar({ game, subtitle, menu }: ChatTopBarProps): JSX.Element {
  // Il titolo è quello che il modello della pagina ha già deciso (`GamePageModel.title`), non un nome grezzo del DTO.
  const { title } = game;
  const placeholder = (
    <span
      aria-hidden="true"
      className="flex h-full w-full items-center justify-center bg-tint-chip text-[17px]"
    >
      🎲
    </span>
  );

  return (
    <GameTintScope
      tint={game.tint}
      as="header"
      className="flex min-h-14 shrink-0 items-center gap-1 bg-tint px-1.5 py-1.5 text-tint-fg lg:px-5 lg:py-2"
    >
      <Link
        href={gamePageHref({ kind: game.kind, id: game.id })}
        aria-label={`Torna a ${title}`}
        className="inline-flex h-11 w-11 shrink-0 items-center justify-center rounded-full outline-none hover:bg-tint-chip focus-visible:ring-2 focus-visible:ring-tint-fg"
      >
        <span aria-hidden="true" className="pb-1 text-[32px] leading-none">
          ‹
        </span>
      </Link>

      <div className="h-[34px] w-[34px] shrink-0 overflow-hidden rounded-md border-2 border-[var(--tint-ring)]">
        {game.coverUrl ? (
          // Il nome del gioco sta nell'h1 accanto: la miniatura non lo ripete.
          <SafeImg
            src={game.coverUrl}
            alt=""
            className="h-full w-full object-cover"
            fallback={placeholder}
          />
        ) : (
          placeholder
        )}
      </div>

      <div className="min-w-0 flex-1 pl-2">
        <h1 className="truncate text-base font-extrabold leading-tight">{title}</h1>
        <p className="truncate text-sm font-semibold">{subtitle}</p>
      </div>

      {menu}
    </GameTintScope>
  );
}
