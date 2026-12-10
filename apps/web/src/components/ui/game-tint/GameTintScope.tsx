/**
 * #5305 (tappa 1 di #5297): lo scope della tinta di un gioco. Mette il nome della tinta in `data-tint`;
 * le utility della tinta (`bg-tint`, `text-tint-fg`, `bg-tint-cta`…) leggono le variabili di quello
 * scope, definite in `styles/design-tokens-canonical.css`. Il client non calcola colori: riceve il nome.
 */
import type { ComponentPropsWithoutRef, JSX } from 'react';

import { DEFAULT_GAME_TINT, type GameTint } from '@/lib/games/game-tint';

type ScopeElement = 'div' | 'section' | 'header' | 'span';

export type GameTintScopeProps = {
  /** Il nome della tinta. Senza (risposta vecchia, gioco non caricato): la tinta della casa. */
  readonly tint: GameTint | null | undefined;
  readonly as?: ScopeElement;
} & Omit<ComponentPropsWithoutRef<'div'>, 'color'>;

export function GameTintScope({
  tint,
  as: Element = 'div',
  children,
  ...rest
}: GameTintScopeProps): JSX.Element {
  return (
    <Element data-tint={tint ?? DEFAULT_GAME_TINT} {...rest}>
      {children}
    </Element>
  );
}
