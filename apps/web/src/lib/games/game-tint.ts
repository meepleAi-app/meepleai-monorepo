/**
 * #5305 (tappa 1 di #5297): le otto tinte del gioco, un elenco chiuso. Il server sceglie la tinta dalla
 * copertina (o la sceglie un admin) e il client riceve solo il nome. I colori stanno nel CSS
 * (`styles/design-tokens-canonical.css`, blocchi `[data-tint="…"]`): qui ci sono solo i nomi.
 */
import { z } from 'zod';

export const GAME_TINTS = [
  'Terracotta',
  'Bosco',
  'Notte',
  'Petrolio',
  'Bordeaux',
  'Viola',
  'Grafite',
  'Sabbia',
] as const;

export const GameTintSchema = z.enum(GAME_TINTS);

export type GameTint = z.infer<typeof GameTintSchema>;

/** La tinta della casa: senza copertina, o quando una risposta non porta la tinta. */
export const DEFAULT_GAME_TINT: GameTint = 'Terracotta';
