import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { RaptorPanel } from '../RaptorPanel';

const baseLabels = {
  title: 'RAPTOR Rebuild',
  description: 'Recursive Abstractive Processing Tree Of Retrieval',
  lockedBadge: 'Non disponibile',
  lockedNote: 'Non si può avviare da qui.',
  lockedCta: 'Ricostruisci RAPTOR',
  rebuildCta: 'Rebuild RAPTOR',
  metrics: {
    lastRebuild: 'Ultimo rebuild',
    summaries: 'Summaries gen.',
  },
  estimateLabel: 'Stima operazione',
  estimateDescription: '~{chunks} chunks → summaries gerarchici',
};

describe('RaptorPanel (Issue #1481)', () => {
  it('renders locked state for free tier with disabled CTA and no upgrade link (#5268)', () => {
    const { container } = render(<RaptorPanel tier="free" labels={baseLabels} />);
    expect(screen.getByText('RAPTOR Rebuild')).toBeInTheDocument();
    expect(screen.getByText('Non disponibile')).toBeInTheDocument(); // locked badge
    expect(screen.getByText('Non si può avviare da qui.')).toBeInTheDocument();
    const lockedBtn = container.querySelector(
      '[data-slot="kb-hub-raptor-locked-cta"]'
    ) as HTMLButtonElement;
    expect(lockedBtn).toBeInTheDocument();
    expect(lockedBtn).toBeDisabled();
    expect(lockedBtn).toHaveTextContent('Ricostruisci RAPTOR');
    // The disabled CTA is the only button: no plan unlocks the rebuild from here.
    expect(screen.getAllByRole('button')).toHaveLength(1);
  });

  it('renders the available state with an enabled rebuild CTA and no badge', () => {
    const onRebuild = vi.fn();
    const { container } = render(
      <RaptorPanel tier="pro" labels={baseLabels} onRebuild={onRebuild} />
    );
    expect(container.querySelector('[data-slot="kb-hub-raptor-badge"]')).not.toBeInTheDocument();
    const rebuildBtn = screen.getByRole('button', { name: 'Rebuild RAPTOR' });
    expect(rebuildBtn).toBeInTheDocument();
    fireEvent.click(rebuildBtn);
    expect(onRebuild).toHaveBeenCalledTimes(1);
  });

  it('hides metrics block when no metrics props provided (P83)', () => {
    const { container } = render(<RaptorPanel tier="free" labels={baseLabels} />);
    expect(container.querySelector('[data-slot="kb-hub-raptor-metrics"]')).not.toBeInTheDocument();
  });

  it('renders metrics block when lastRebuild + summaries provided', () => {
    const { container } = render(
      <RaptorPanel
        tier="pro"
        labels={baseLabels}
        lastRebuildRelative="12 gg fa"
        summariesCount={147}
      />
    );
    expect(container.querySelector('[data-slot="kb-hub-raptor-metrics"]')).toBeInTheDocument();
    expect(screen.getByText('12 gg fa')).toBeInTheDocument();
    expect(screen.getByText('147')).toBeInTheDocument();
  });

  it('renders estimate block only when pro tier + estimateChunks + (cost or duration)', () => {
    const { container, rerender } = render(
      <RaptorPanel tier="pro" labels={baseLabels} estimateChunks={1247} estimatedCost="$1.20" />
    );
    expect(container.querySelector('[data-slot="kb-hub-raptor-estimate"]')).toBeInTheDocument();
    expect(screen.getByText('$1.20')).toBeInTheDocument();
    // Locale-tolerant: jsdom may render "1247" instead of "1.247" (it-IT thousand sep).
    expect(
      screen.getByText(text => /^~1[.,]?247 chunks → summaries gerarchici$/.test(text))
    ).toBeInTheDocument();

    // Free tier: estimate hidden even if data provided
    rerender(
      <RaptorPanel tier="free" labels={baseLabels} estimateChunks={1247} estimatedCost="$1.20" />
    );
    expect(container.querySelector('[data-slot="kb-hub-raptor-estimate"]')).not.toBeInTheDocument();
  });
});
