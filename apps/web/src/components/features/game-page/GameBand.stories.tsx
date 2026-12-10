/**
 * #5305 (tappa 1 di #5297): la fascia del gioco nelle otto tinte. Mockup approvato:
 * admin-mockups/design_files/primitive-game-band.html. Le copertine qui sono assenti o sfumature di
 * prova: nell'app arrivano dal nostro storage.
 */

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
    rulesReady: true,
    onPlay: noop,
    onAsk: noop,
  },
  parameters: { layout: 'fullscreen' },
} satisfies Meta<typeof GameBand>;

export default meta;
type Story = StoryObj<typeof meta>;

export const Default: Story = {};

export const RulesMissing: Story = {
  args: { tint: 'Sabbia', title: 'Splendor', rulesReady: false },
};

export const NoCover: Story = {
  args: { tint: 'Terracotta', title: 'Il gioco di Marco', meta: 'gioco privato · 2–6 giocatori' },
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
