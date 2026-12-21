import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { HubDefault } from '../HubDefault';
import type { KbPdf } from '../PdfRow';

const baseLabels = {
  headerSubtitle: 'Knowledge Base',
  uploadCta: '+ Carica PDF',
  reindexAllCta: '⟳ Re-index all',
  statsStrip: {
    docs: '{count} documenti',
    chunks: '{count} chunks',
    embeddings: '{count} embeddings',
    lastReindex: 'ultima reindex {relative}',
    coverage: 'Copertura: {level}',
  },
  coverage: {
    None: 'Nessuna',
    Basic: 'Base',
    Standard: 'Standard',
    Complete: 'Completa',
  },
  columnHeaders: {
    document: 'Documento',
    status: 'Stato',
    uploaded: 'Caricato',
  },
  pdfRow: {
    openCta: 'Apri',
    openAria: 'Apri dettaglio {pdfName}',
    chunksLabel: '{count} chunks',
    status: {
      ready: 'Ready',
      indexing: 'Indexing',
      stale: 'Stale',
      failed: 'Failed',
    },
  },
};

const basePdfs: KbPdf[] = [
  { id: 'p1', name: 'Rulebook v2', sizeFormatted: '45 MB', uploadedAtRelative: '2 gg fa' },
  { id: 'p2', name: 'Scenario Book', sizeFormatted: '62 MB', uploadedAtRelative: '5 gg fa' },
];

const baseGame = { title: 'Gloomhaven', emoji: '⚔️' };

describe('HubDefault (Issue #1481)', () => {
  // #1816 P3-7 Phase 2 — indexing-pending banner.
  describe('indexingPending banner (#1816 P3-7)', () => {
    const labelsWithBadge = {
      ...baseLabels,
      indexingBadge: '⏳ Indexing in progress',
      indexingDescription: 'The document is uploaded but not yet searchable from chat.',
    };

    it('does NOT render the indexing banner by default (prop omitted)', () => {
      const { container } = render(
        <HubDefault
          game={baseGame}
          documentCount={0}
          coverageLevel="None"
          pdfs={basePdfs}
          labels={labelsWithBadge}
          onUpload={() => {}}
          onReindexAll={() => {}}
          onPdfAction={() => {}}
        />
      );
      expect(
        container.querySelector('[data-slot="kb-hub-default-indexing-banner"]')
      ).not.toBeInTheDocument();
    });

    it('renders the indexing banner + description when indexingPending=true', () => {
      const { container } = render(
        <HubDefault
          game={baseGame}
          documentCount={0}
          coverageLevel="None"
          pdfs={basePdfs}
          labels={labelsWithBadge}
          onUpload={() => {}}
          onReindexAll={() => {}}
          onPdfAction={() => {}}
          indexingPending={true}
        />
      );
      const banner = container.querySelector('[data-slot="kb-hub-default-indexing-banner"]');
      expect(banner).toBeInTheDocument();
      expect(banner).toHaveAttribute('role', 'status');
      expect(banner).toHaveAttribute('aria-live', 'polite');
      expect(screen.getByText('⏳ Indexing in progress')).toBeInTheDocument();
      expect(
        screen.getByText('The document is uploaded but not yet searchable from chat.')
      ).toBeInTheDocument();
    });

    it('does NOT render the banner when indexingPending=true but labels.indexingBadge is missing', () => {
      const { container } = render(
        <HubDefault
          game={baseGame}
          documentCount={0}
          coverageLevel="None"
          pdfs={basePdfs}
          labels={baseLabels}
          onUpload={() => {}}
          onReindexAll={() => {}}
          onPdfAction={() => {}}
          indexingPending={true}
        />
      );
      expect(
        container.querySelector('[data-slot="kb-hub-default-indexing-banner"]')
      ).not.toBeInTheDocument();
    });
  });

  // #5332: the page passes onReindexAll only to who may rebuild the KB (the server says so).
  it('renders the reindex-all CTA only when onReindexAll is given', () => {
    const props = {
      game: baseGame,
      documentCount: 1,
      coverageLevel: 'Basic' as const,
      pdfs: basePdfs,
      labels: baseLabels,
      onUpload: () => {},
      onPdfAction: () => {},
    };
    const { container, rerender } = render(<HubDefault {...props} />);
    expect(
      container.querySelector('[data-slot="kb-hub-default-reindex-cta"]')
    ).not.toBeInTheDocument();

    const onReindexAll = vi.fn();
    rerender(<HubDefault {...props} onReindexAll={onReindexAll} />);
    const cta = container.querySelector(
      '[data-slot="kb-hub-default-reindex-cta"]'
    ) as HTMLElement | null;
    expect(cta).toBeInTheDocument();
    if (cta) fireEvent.click(cta);
    expect(onReindexAll).toHaveBeenCalledTimes(1);
  });

  it('renders game title with " · KB" suffix and header subtitle', () => {
    render(
      <HubDefault
        game={baseGame}
        documentCount={12}
        coverageLevel="Standard"
        pdfs={basePdfs}
        labels={baseLabels}
        onUpload={() => {}}
        onReindexAll={() => {}}
        onPdfAction={() => {}}
      />
    );
    expect(screen.getByText('Gloomhaven · KB')).toBeInTheDocument();
    expect(screen.getByText('Knowledge Base')).toBeInTheDocument();
  });

  it('renders stats strip with docs + coverage by default (P83 hides others)', () => {
    const { container } = render(
      <HubDefault
        game={baseGame}
        documentCount={12}
        coverageLevel="Standard"
        pdfs={basePdfs}
        labels={baseLabels}
        onUpload={() => {}}
        onReindexAll={() => {}}
        onPdfAction={() => {}}
      />
    );
    expect(container.querySelector('[data-slot="kb-hub-default-stats-strip"]')).toBeInTheDocument();
    expect(screen.getByText('12 documenti')).toBeInTheDocument();
    expect(screen.getByText('Copertura: Standard')).toBeInTheDocument();
    expect(screen.queryByText(/chunks$/)).not.toBeInTheDocument();
    expect(screen.queryByText(/embeddings$/)).not.toBeInTheDocument();
  });

  it('does NOT render the bottom drop-zone CTA when labels.dropZoneCta is missing (F10 #1974)', () => {
    const { container } = render(
      <HubDefault
        game={baseGame}
        documentCount={2}
        coverageLevel="Basic"
        pdfs={basePdfs}
        labels={baseLabels}
        onUpload={() => {}}
        onReindexAll={() => {}}
        onPdfAction={() => {}}
      />
    );
    expect(
      container.querySelector('[data-slot="kb-hub-default-drop-zone"]')
    ).not.toBeInTheDocument();
  });

  it('renders the bottom drop-zone CTA and wires onUpload when label is provided (F10 #1974)', () => {
    const onUpload = vi.fn();
    const { container } = render(
      <HubDefault
        game={baseGame}
        documentCount={2}
        coverageLevel="Basic"
        pdfs={basePdfs}
        labels={{ ...baseLabels, dropZoneCta: 'Trascina un PDF qui o clicca per caricarlo' }}
        onUpload={onUpload}
        onReindexAll={() => {}}
        onPdfAction={() => {}}
      />
    );
    const dropZone = container.querySelector('[data-slot="kb-hub-default-drop-zone"]');
    expect(dropZone).toBeInTheDocument();
    expect(dropZone).toHaveTextContent('Trascina un PDF qui o clicca per caricarlo');
    fireEvent.click(dropZone!);
    expect(onUpload).toHaveBeenCalledTimes(1);
  });

  it('renders each stat as a separate tag-style chip (F5 #1974)', () => {
    // F5 regression guard: the stats strip moved from a single dot-separated
    // mono line to a row of bordered chips so the metrics are scannable at
    // a glance. Each visible stat must carry its own `kb-hub-default-stats-chip`
    // slot so the chip styling cannot regress to a monolithic container.
    const { container } = render(
      <HubDefault
        game={baseGame}
        documentCount={4}
        coverageLevel="Standard"
        pdfs={basePdfs}
        labels={baseLabels}
        chunks={1247}
        embeddings={4891}
        lastReindexRelative="3 gg fa"
        onUpload={() => {}}
        onReindexAll={() => {}}
        onPdfAction={() => {}}
      />
    );
    const chips = container.querySelectorAll('[data-slot="kb-hub-default-stats-chip"]');
    // docs + chunks + embeddings + lastReindex + coverage = 5 chips.
    expect(chips).toHaveLength(5);
  });

  it('renders deferred stats strip metrics when chunks/embeddings/lastReindex provided', () => {
    render(
      <HubDefault
        game={baseGame}
        documentCount={12}
        coverageLevel="Complete"
        pdfs={basePdfs}
        labels={baseLabels}
        chunks={1247}
        embeddings={4891}
        lastReindexRelative="3 gg fa"
        onUpload={() => {}}
        onReindexAll={() => {}}
        onPdfAction={() => {}}
      />
    );
    // Locale-tolerant: jsdom may render "1247" instead of "1.247" (it-IT thousand sep).
    expect(screen.getByText(/^1[.,]?247 chunks$/)).toBeInTheDocument();
    expect(screen.getByText(/^4[.,]?891 embeddings$/)).toBeInTheDocument();
    expect(screen.getByText('ultima reindex 3 gg fa')).toBeInTheDocument();
  });

  it('renders PDF list with one row per pdf', () => {
    const { container } = render(
      <HubDefault
        game={baseGame}
        documentCount={2}
        coverageLevel="Basic"
        pdfs={basePdfs}
        labels={baseLabels}
        onUpload={() => {}}
        onReindexAll={() => {}}
        onPdfAction={() => {}}
      />
    );
    expect(container.querySelectorAll('[data-slot="kb-hub-pdf-row"]')).toHaveLength(2);
    expect(screen.getByText('Rulebook v2')).toBeInTheDocument();
    expect(screen.getByText('Scenario Book')).toBeInTheDocument();
  });

  it('invokes onUpload + onReindexAll + onPdfAction handlers', () => {
    const onUpload = vi.fn();
    const onReindexAll = vi.fn();
    const onPdfAction = vi.fn();
    render(
      <HubDefault
        game={baseGame}
        documentCount={2}
        coverageLevel="Standard"
        pdfs={basePdfs}
        labels={baseLabels}
        onUpload={onUpload}
        onReindexAll={onReindexAll}
        onPdfAction={onPdfAction}
      />
    );
    fireEvent.click(screen.getByRole('button', { name: '+ Carica PDF' }));
    expect(onUpload).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByRole('button', { name: '⟳ Re-index all' }));
    expect(onReindexAll).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByRole('button', { name: /Apri dettaglio Rulebook v2/ }));
    expect(onPdfAction).toHaveBeenCalledWith('p1');
  });
});
