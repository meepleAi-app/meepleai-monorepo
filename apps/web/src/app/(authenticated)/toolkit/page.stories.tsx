/**
 * sp4-toolkit-detail — DS-17-13 #2220 sub-issue.
 *
 * Mockup parity: `admin-mockups/design_files/sp4-toolkit-detail.{html,jsx}`.
 *
 * Multi-route mockup (P254 canonical pattern):
 * Per MOCKUPS_INDEX line 150, `sp4-toolkit-detail.html` maps to:
 * - `/toolkit` (canonical, this story)
 * - `/toolkit/{sub-routes}`
 * - `/library/[gameId]/toolbox` (was the M4 "In arrivo" Toolbox tab of the tabbed game page, EPIC #2096 PR #2207; since #5315 a redirect to the game page — NOT rendered by this story)
 * - `/library/[gameId]/toolkit` (was the toolkit launcher, a way to start a game; since #5315 a redirect to the game page — NOT rendered by this story)
 * - `/library/private/[id]/toolkit/configure`
 *
 * POST-EPIC #2096 reconciliation note: the M4 Toolbox tab on the /library route was a placeholder
 * (1-Card "In arrivo" pattern), retired with the tabs by #5315. sp4-toolkit-detail mockup
 * represents the full Toolkit Hub flow: /toolkit (this story) is the standalone Toolkit hub.
 */

import ToolkitHubPage from './page';

import type { Meta, StoryObj } from '@storybook/react';

const meta: Meta<typeof ToolkitHubPage> = {
  title: 'Authenticated / sp4-toolkit-detail',
  component: ToolkitHubPage,
  parameters: {
    layout: 'fullscreen',
    nextjs: { appDirectory: true },
    viewport: { defaultViewport: 'desktop' },
    docs: {
      description: {
        component:
          '#2220 DS-17-13. Toolkit hub canonical (P254 multi-route). POST-EPIC #2096 reconciliation: /library/[gameId]/toolbox was a placeholder tab (M4 PR #2207), a redirect to the game page since #5315; separate from this Toolkit hub.',
      },
    },
    // `Default` export (empty args) covers the canonical `default` state — no
    // `mswForState('default')` string literal for lint:storybook-states to detect
    // (#2342 Task 4 bonifica).
    canonicalStates: ['default'],
  },
};

export default meta;

type Story = StoryObj<typeof ToolkitHubPage>;

export const Default: Story = {};
