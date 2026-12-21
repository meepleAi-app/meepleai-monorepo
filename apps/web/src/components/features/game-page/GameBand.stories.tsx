/**
 * #5305 (tappa 1 di #5297): la fascia del gioco nelle otto tinte. Mockup approvato:
 * admin-mockups/design_files/primitive-game-band.html. Le copertine qui sono assenti o sfumature di
 * prova: nell'app arrivano dal nostro storage.
 *
 * #5315 (tappa 2): gli stati delle regole sulla pastiglia, come nel mockup
 * admin-mockups/design_files/page-game-and-who-plays.html (stati `default`, `rules-missing`, `rules-locked`), più
 * quello di un gioco nella lista dei desideri, da cui il possesso non si dichiara.
 */

import { PAGE_RULES_STATUSES } from '@/lib/games/game-rules-status';
import { GAME_TINTS } from '@/lib/games/game-tint';

import { GameBand } from './GameBand';

import type { Meta, StoryObj } from '@storybook/react';

const noop = () => undefined;

const meta = {
  title: 'Features/GamePage/GameBand',
  component: GameBand,
  args: {
    tint: 'Bosco',
    title: 'Wingspan',
    meta: '1–5 giocatori · 40–70 min',
    coverUrl: null,
    rules: 'ready',
    onPlay: noop,
    onAsk: noop,
  },
  argTypes: {
    rules: { control: 'inline-radio', options: [...PAGE_RULES_STATUSES] },
  },
  parameters: { layout: 'fullscreen' },
} satisfies Meta<typeof GameBand>;

export default meta;
type Story = StoryObj<typeof meta>;

export const Default: Story = {};

/** Nessun PDF con un indice: «Chiedi alle regole» porterà al caricamento. */
export const RulesMissing: Story = {
  args: { tint: 'Sabbia', title: 'Splendor', meta: '2–4 giocatori · 30 min', rules: 'missing' },
};

/** Il PDF è arrivato ed è in lavorazione: il pallino è tratteggiato. */
export const RulesProcessing: Story = {
  args: { tint: 'Notte', title: 'Descent', meta: '1–4 giocatori · 120 min', rules: 'processing' },
};

/** Il possesso non è dichiarato (RAG, regola 3): le regole sono di chi ha il gioco. */
export const RulesLocked: Story = {
  args: { tint: 'Bordeaux', title: 'Love Letter', meta: '2–6 giocatori · 20 min', rules: 'locked' },
};

/** Bloccate per un gioco nella lista dei desideri: la pastiglia non chiede una dichiarazione che il dominio rifiuta. */
export const RulesOwnersOnly: Story = {
  args: {
    tint: 'Bordeaux',
    title: 'Love Letter',
    meta: '2–6 giocatori · 20 min',
    rules: 'owners-only',
  },
};

/** Lo stato non è ancora noto, o la lettura è fallita: nessuna pastiglia, il suo posto resta, i pulsanti ci sono. */
export const RulesUnknown: Story = {
  args: { rules: undefined },
};

export const NoCover: Story = {
  args: {
    tint: 'Terracotta',
    title: 'Il gioco di Marco',
    meta: 'gioco privato · 2–6 giocatori',
    rules: 'missing',
  },
};

/** Gli stati delle regole, uno sotto l'altro, nella stessa tinta. */
export const AllRulesStates: Story = {
  render: args => (
    <div className="flex flex-col gap-4 bg-background p-4">
      {PAGE_RULES_STATUSES.map(rules => (
        <GameBand key={rules} {...args} rules={rules} title={`Wingspan · ${rules}`} />
      ))}
    </div>
  ),
};

/** Le otto tinte, una sotto l'altra: nel tema scuro di Storybook la fascia non cambia. */
export const AllTints: Story = {
  render: args => (
    <div className="flex flex-col gap-4 bg-background p-4">
      {GAME_TINTS.map(tint => (
        <GameBand key={tint} {...args} tint={tint} title={tint} />
      ))}
    </div>
  ),
};
