/**
 * #5305 (tappa 1 di #5297): la card «Tinta» della pagina admin di un gioco del catalogo. Mockup approvato:
 * `admin-mockups/design_files/primitive-game-band.html` (sezione admin).
 *
 * «Automatica» segue la copertina della card; una tinta scelta qui resta anche se la copertina cambia,
 * finché non si torna ad «Automatica». La scelta si salva subito (`PUT …/tint`); se il salvataggio
 * fallisce, la card lo dice e torna alla scelta di prima.
 */
'use client';

import { useId, useState, type JSX } from 'react';

import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/data-display/card';
import { GameTintScope } from '@/components/ui/game-tint';
import { RadioGroup, RadioGroupItem } from '@/components/ui/primitives/radio-group';
import { api } from '@/lib/api';
import { GAME_TINTS, type GameTint } from '@/lib/games/game-tint';

const AUTOMATIC = 'automatic';

export interface GameTintCardProps {
  readonly gameId: string;
  /** La tinta effettiva del gioco, dal dettaglio del catalogo. */
  readonly tint: GameTint;
  /** Vero se la tinta è stata scelta a mano. */
  readonly tintIsOverridden: boolean;
  /** Dopo un salvataggio riuscito: per rileggere il gioco. */
  readonly onSaved?: () => void;
}

export function GameTintCard({
  gameId,
  tint,
  tintIsOverridden,
  onSaved,
}: GameTintCardProps): JSX.Element {
  const titleId = useId();
  const fromProps = tintIsOverridden ? tint : AUTOMATIC;
  const [choice, setChoice] = useState<string>(fromProps);
  const [lastFromProps, setLastFromProps] = useState<string>(fromProps);
  const [saving, setSaving] = useState(false);
  const [saved, setSaved] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);

  // La pagina rilegge il gioco (dopo un salvataggio, o perché un altro admin l'ha cambiato): la card
  // segue i props nuovi, ma non mentre un salvataggio è in corso.
  if (fromProps !== lastFromProps && !saving) {
    setLastFromProps(fromProps);
    setChoice(fromProps);
  }

  async function choose(next: string): Promise<void> {
    if (next === choice || saving) return;
    const previous = choice;
    setChoice(next);
    setSaving(true);
    setSaved(null);
    setFailed(false);
    try {
      await api.sharedGames.setTint(gameId, next === AUTOMATIC ? null : (next as GameTint));
      setSaved(next === AUTOMATIC ? 'automatica' : next);
      onSaved?.();
    } catch {
      setChoice(previous);
      setFailed(true);
    } finally {
      setSaving(false);
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle id={titleId} className="text-base font-extrabold">
          Tinta
        </CardTitle>
        <p className="text-sm text-muted-foreground">
          Colore della fascia del gioco. Automatica: calcolata dalla copertina.
        </p>
      </CardHeader>
      <CardContent className="space-y-3">
        <RadioGroup
          name={`game-tint-${gameId}`}
          value={choice}
          onValueChange={value => void choose(value)}
          disabled={saving}
          aria-labelledby={titleId}
          className="gap-1"
        >
          <label className="flex items-center gap-3 rounded-md p-2 hover:bg-muted">
            <RadioGroupItem value={AUTOMATIC} aria-label="Automatica" disabled={saving} />
            {tintIsOverridden ? (
              // Con una tinta scelta a mano il dettaglio porta solo quella: la tinta calcolata non si
              // conosce, e la tinta della casa al suo posto direbbe il falso.
              <span
                data-testid="game-tint-automatic-swatch"
                aria-hidden="true"
                className="h-6 w-6 shrink-0 rounded-sm border border-dashed border-border-strong bg-muted"
              />
            ) : (
              <GameTintScope
                tint={tint}
                as="span"
                data-testid="game-tint-automatic-swatch"
                aria-hidden="true"
                className="h-6 w-6 shrink-0 rounded-sm border border-border-strong bg-tint"
              />
            )}
            <span className="text-sm">
              Automatica
              <span className="block text-xs text-muted-foreground">
                {tintIsOverridden ? 'dalla copertina' : `ora ${tint}, dalla copertina`}
              </span>
            </span>
          </label>
          <div className="grid grid-cols-2 gap-x-3 gap-y-1">
            {GAME_TINTS.map(name => (
              <label
                key={name}
                className="flex items-center gap-3 rounded-md p-2 text-sm hover:bg-muted"
              >
                <RadioGroupItem value={name} aria-label={name} disabled={saving} />
                <GameTintScope
                  tint={name}
                  aria-hidden="true"
                  className="h-6 w-6 shrink-0 rounded-sm border border-border-strong bg-tint"
                />
                {name}
              </label>
            ))}
          </div>
        </RadioGroup>
        {saved ? (
          <p role="status" className="text-xs font-bold text-muted-foreground">
            ✓ Tinta salvata: {saved === 'automatica' ? 'automatica' : saved}
          </p>
        ) : null}
        {failed ? (
          <p role="alert" className="text-xs font-bold text-destructive-text">
            Tinta non salvata: riprova.
          </p>
        ) : null}
      </CardContent>
    </Card>
  );
}
