/**
 * KbHubContent orchestrator tests (Issue #1481).
 *
 * Validates loading/error/empty/default states + delete + reindex flow wiring.
 * Hooks are mocked to isolate orchestrator FSM and i18n label resolution.
 * P71: MESSAGES subset covers all new `pages.library.gameDetail.kb.*` keys.
 */

import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { toast } from 'sonner';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { KbHubContent } from '../_content';

// ─── Hook mocks ──────────────────────────────────────────
const mockUseUserKbStatus = vi.fn();
const mockUseGamePdfs = vi.fn();
const mockUseReindexKb = vi.fn();
const mockUseRebuildRaptor = vi.fn();
const mockUseDeletePdf = vi.fn();

vi.mock('@/hooks/queries/useKbHub', () => ({
  useUserKbStatus: (gameId?: string) => mockUseUserKbStatus(gameId),
  useGamePdfs: (gameId?: string) => mockUseGamePdfs(gameId),
  useReindexKb: (gameId: string) => mockUseReindexKb(gameId),
  useRebuildRaptor: (gameId: string) => mockUseRebuildRaptor(gameId),
  useDeletePdf: (gameId: string) => mockUseDeletePdf(gameId),
}));

// F4 #1974: KbHubContent now consults useLibraryGameDetail to resolve the
// game title. Mock it as a simple identity hook returning `{ gameTitle }`
// from a per-test fixture so the orchestrator doesn't need a QueryClient.
const mockUseLibraryGameDetail = vi.fn();
vi.mock('@/hooks/queries/useLibrary', () => ({
  useLibraryGameDetail: (gameId: string) => mockUseLibraryGameDetail(gameId),
}));

// #4257: la CTA di upload apre PdfUploadModal, lo stesso delle card della libreria. Il doppio
// espone cio' che la pagina gli passa e un pulsante per simulare un upload riuscito.
vi.mock('@/components/library/PdfUploadModal', () => ({
  PdfUploadModal: (props: {
    isOpen: boolean;
    onClose: () => void;
    gameId: string;
    gameTitle: string;
    onUploadSuccess?: () => void;
  }) =>
    props.isOpen ? (
      <div
        data-testid="pdf-upload-modal"
        data-game-id={props.gameId}
        data-game-title={props.gameTitle}
      >
        <button type="button" onClick={props.onUploadSuccess}>
          upload-done
        </button>
        <button type="button" onClick={props.onClose}>
          upload-close
        </button>
      </div>
    ) : null,
}));

// La pagina dice all'utente cosa e' successo al PDF (cancellato, scollegato, tenuto); il doppio permette
// di asserire il messaggio senza montare un Toaster.
vi.mock('sonner', () => ({
  toast: { error: vi.fn(), info: vi.fn(), success: vi.fn() },
}));

// Mock useTranslation with a lightweight lookup in MESSAGES dict (defined below).
// Avoids react-intl IntlProvider initialization that becomes pathological under the
// scale of orchestrator label assembly (~90 t() calls per render).
vi.mock('@/hooks/useTranslation', () => ({
  useTranslation: () => ({
    t: (key: string, values?: Record<string, unknown>) => {
      const template = MESSAGES[key] ?? key;
      if (!values) return template;
      let result = template;
      for (const [k, v] of Object.entries(values)) {
        result = result.replace(`{${k}}`, String(v));
      }
      return result;
    },
    formatMessage: ({ id }: { id: string }) => MESSAGES[id] ?? id,
    locale: 'it',
    formatNumber: (n: number) => String(n),
    formatDate: (d: Date) => d.toISOString(),
    formatTime: (d: Date) => d.toISOString(),
    formatRelativeTime: (n: number) => String(n),
  }),
  FormattedMessage: () => null,
  FormattedDate: () => null,
  FormattedTime: () => null,
  FormattedNumber: () => null,
}));

// ─── MESSAGES (P71): mirror src/locales/it.json pages.library.gameDetail.kb.* ─
const MESSAGES: Record<string, string> = {
  'pages.library.gameDetail.kb.empty.title': 'Nessun PDF indicizzato',
  'pages.library.gameDetail.kb.empty.description': 'Carica il primo documento PDF per {gameTitle}.',
  'pages.library.gameDetail.kb.empty.ctaLabel': 'Carica primo documento',
  'pages.library.gameDetail.kb.empty.supportedFormats': 'Formati: PDF',
  'pages.library.gameDetail.kb.header.titleSuffix': 'Knowledge Base',
  'pages.library.gameDetail.kb.header.uploadCta': '+ Carica PDF',
  'pages.library.gameDetail.kb.header.reindexAllCta': 'Re-index all',
  'pages.library.gameDetail.kb.header.dropZoneCta': 'Trascina un PDF qui o clicca per caricarlo',
  'pages.library.gameDetail.kb.stats.docs': '{count} documenti',
  'pages.library.gameDetail.kb.stats.docsLabel': 'Documenti',
  'pages.library.gameDetail.kb.stats.chunksLabel': 'Chunks',
  'pages.library.gameDetail.kb.stats.chunksTemplate': '{count} chunks',
  'pages.library.gameDetail.kb.stats.embeddingsLabel': 'Embeddings',
  'pages.library.gameDetail.kb.stats.embeddingsTemplate': '{count} embeddings',
  'pages.library.gameDetail.kb.stats.lastReindexLabel': 'Ultima idx.',
  'pages.library.gameDetail.kb.stats.lastReindexTemplate': 'ultima reindex {relative}',
  'pages.library.gameDetail.kb.stats.raptorLabel': 'RAPTOR last',
  'pages.library.gameDetail.kb.stats.coverageLabel': 'Copertura',
  'pages.library.gameDetail.kb.stats.coverageStripLabel': 'Copertura: {level}',
  'pages.library.gameDetail.kb.stats.coverage.None': 'Nessuna',
  'pages.library.gameDetail.kb.stats.coverage.Basic': 'Base',
  'pages.library.gameDetail.kb.stats.coverage.Standard': 'Standard',
  'pages.library.gameDetail.kb.stats.coverage.Complete': 'Completa',
  'pages.library.gameDetail.kb.stats.cardTitle': 'KB Coverage Stats',
  'pages.library.gameDetail.kb.stats.cardSubtitle': 'Metriche',
  'pages.library.gameDetail.kb.stats.indexingBadge': '⏳ Indicizzazione in corso',
  'pages.library.gameDetail.kb.stats.indexingDescription':
    'Il documento è caricato ma non ancora ricercabile dalla chat.',
  'pages.library.gameDetail.kb.stats.lifetimeCostLabel': 'Costo lifetime',
  'pages.library.gameDetail.kb.stats.sparklineLabel': 'Consumo',
  'pages.library.gameDetail.kb.stats.sparklineStart': '-7gg',
  'pages.library.gameDetail.kb.stats.sparklineEnd': 'oggi',
  'pages.library.gameDetail.kb.stats.columnHeaders.document': 'Documento',
  'pages.library.gameDetail.kb.stats.columnHeaders.status': 'Stato',
  'pages.library.gameDetail.kb.stats.columnHeaders.uploaded': 'Caricato',
  'pages.library.gameDetail.kb.pdfRow.openCta': 'Apri',
  'pages.library.gameDetail.kb.pdfRow.openAria': 'Apri {pdfName}',
  'pages.library.gameDetail.kb.pdfRow.chunksTemplate': '{count} chunks',
  'pages.library.gameDetail.kb.pdfRow.status.ready': 'Ready',
  'pages.library.gameDetail.kb.pdfRow.status.indexing': 'Indexing',
  'pages.library.gameDetail.kb.pdfRow.status.stale': 'Stale',
  'pages.library.gameDetail.kb.pdfRow.status.failed': 'Failed',
  'pages.library.gameDetail.kb.actionsMenu.headerSubtitle': '{size} · {date}',
  'pages.library.gameDetail.kb.actionsMenu.open.label': 'Apri dettaglio',
  'pages.library.gameDetail.kb.actionsMenu.open.description': 'Vedi chunks',
  'pages.library.gameDetail.kb.actionsMenu.open.icon': '↗',
  'pages.library.gameDetail.kb.actionsMenu.reindex.label': 'Re-index',
  'pages.library.gameDetail.kb.actionsMenu.reindex.description': 'Rielabora',
  'pages.library.gameDetail.kb.actionsMenu.reindex.icon': '⟳',
  'pages.library.gameDetail.kb.actionsMenu.cost.label': 'Costo',
  'pages.library.gameDetail.kb.actionsMenu.cost.description': 'Token',
  'pages.library.gameDetail.kb.actionsMenu.cost.icon': '📋',
  'pages.library.gameDetail.kb.actionsMenu.move.label': 'Sposta',
  'pages.library.gameDetail.kb.actionsMenu.move.description': 'Altra KB',
  'pages.library.gameDetail.kb.actionsMenu.move.icon': '📦',
  'pages.library.gameDetail.kb.actionsMenu.delete.label': 'Elimina',
  'pages.library.gameDetail.kb.actionsMenu.delete.description': 'Rimuovi',
  'pages.library.gameDetail.kb.actionsMenu.delete.icon': '🗑',
  'pages.library.gameDetail.kb.reindexModal.title': 'Re-index full KB',
  'pages.library.gameDetail.kb.reindexModal.subtitle': '{gameTitle} · {docCount} documenti',
  'pages.library.gameDetail.kb.reindexModal.costHeader': 'Stima costo',
  'pages.library.gameDetail.kb.reindexModal.description': 'Rielabora tutto.',
  'pages.library.gameDetail.kb.reindexModal.reindexCta': 'Re-index',
  'pages.library.gameDetail.kb.reindexModal.cancelCta': 'Annulla',
  'pages.library.gameDetail.kb.reindexModal.runningTitle': 'In corso',
  'pages.library.gameDetail.kb.reindexModal.jobIdLabel': 'Job ID',
  'pages.library.gameDetail.kb.reindexModal.progressTemplate': '{processed} / {total} chunks',
  'pages.library.gameDetail.kb.reindexModal.doneTitle': 'Completato',
  'pages.library.gameDetail.kb.reindexModal.doneSummaryTemplate':
    '{chunks} chunks · {embeddings} embeddings · costo {cost}',
  'pages.library.gameDetail.kb.reindexModal.closeCta': 'Chiudi',
  'pages.library.gameDetail.kb.raptor.title': 'RAPTOR Rebuild',
  'pages.library.gameDetail.kb.raptor.description': 'RAPTOR descrizione',
  'pages.library.gameDetail.kb.raptor.lockedBadge': 'Non disponibile',
  'pages.library.gameDetail.kb.raptor.lockedNote': 'Non si può avviare da qui.',
  'pages.library.gameDetail.kb.raptor.lockedCta': 'Ricostruisci RAPTOR',
  'pages.library.gameDetail.kb.raptor.rebuildCta': 'Rebuild',
  'pages.library.gameDetail.kb.raptor.metrics.lastRebuild': 'Ultimo',
  'pages.library.gameDetail.kb.raptor.metrics.summaries': 'Summaries',
  'pages.library.gameDetail.kb.raptor.estimateLabel': 'Stima',
  'pages.library.gameDetail.kb.raptor.estimateDescription': '~{chunks} chunks',
  'pages.library.gameDetail.kb.delete.title': 'Confermi eliminazione PDF?',
  'pages.library.gameDetail.kb.delete.subtitlePrefix': 'PDF:',
  'pages.library.gameDetail.kb.delete.listHeader': 'Sarà eliminato:',
  'pages.library.gameDetail.kb.delete.warning': 'Irreversibile',
  'pages.library.gameDetail.kb.delete.deleteCta': 'Elimina',
  'pages.library.gameDetail.kb.delete.cancelCta': 'Annulla',
  'pages.library.gameDetail.kb.errors.loadFailed': 'Caricamento fallito',
  'pages.library.gameDetail.kb.errors.reindexFailed': 'Reindex fallito',
  'pages.library.gameDetail.kb.errors.raptorFailed': 'Raptor fallito',
  'pages.library.gameDetail.kb.errors.deleteFailed': 'Delete fallito',
  'pages.library.gameDetail.kb.deleteOutcome.unlinked':
    'PDF scollegato da questo gioco, non cancellato',
  'pages.library.gameDetail.kb.deleteOutcome.kept': 'PDF non cancellato: lo usano altri giochi',
};

function renderWithIntl(node: ReactNode): ReturnType<typeof render> {
  return render(<>{node}</>);
}

const GAME_ID = '11111111-1111-1111-1111-111111111111';

function pdfFixture(
  overrides: Partial<{ id: string; name: string; bytes: number; processingState: string }> = {}
): {
  id: string;
  name: string;
  pageCount: number;
  fileSizeBytes: number;
  uploadedAt: string;
  source: 'Custom';
  processingState: string;
} {
  return {
    id: overrides.id ?? 'p1',
    name: overrides.name ?? 'Rulebook v2',
    pageCount: 50,
    fileSizeBytes: overrides.bytes ?? 47185920,
    uploadedAt: '2026-05-20T00:00:00Z',
    source: 'Custom',
    // F6 #1974: BE field — keeps the orchestrator default-mapping path
    // exercised when tests don't care, and lets specific tests override.
    processingState: overrides.processingState ?? 'Ready',
  };
}

describe('KbHubContent orchestrator (Issue #1481)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockUseReindexKb.mockReturnValue({ mutateAsync: vi.fn() });
    mockUseRebuildRaptor.mockReturnValue({ mutateAsync: vi.fn() });
    mockUseDeletePdf.mockReturnValue({ mutateAsync: vi.fn() });
    // F4 #1974 default: catalog game title resolved; tests override per case.
    mockUseLibraryGameDetail.mockReturnValue({
      data: { gameTitle: 'Catan' },
      isLoading: false,
      isError: false,
    });
  });

  it('renders skeleton while either query is loading', () => {
    mockUseUserKbStatus.mockReturnValue({ isLoading: true, data: null, isError: false });
    mockUseGamePdfs.mockReturnValue({ isLoading: true, data: [], isError: false });
    const { container } = renderWithIntl(<KbHubContent gameId={GAME_ID} />);
    expect(container.querySelector('[data-slot="kb-hub-skeleton"]')).toBeInTheDocument();
  });

  it('renders error alert when status query errors', () => {
    mockUseUserKbStatus.mockReturnValue({
      isLoading: false,
      isError: true,
      data: null,
    });
    mockUseGamePdfs.mockReturnValue({ isLoading: false, isError: false, data: [] });
    const { container } = renderWithIntl(<KbHubContent gameId={GAME_ID} />);
    expect(container.querySelector('[data-slot="kb-hub-error"]')).toBeInTheDocument();
    expect(screen.getByText('Caricamento fallito')).toBeInTheDocument();
  });

  it('renders EmptyState when no PDFs', () => {
    mockUseUserKbStatus.mockReturnValue({
      isLoading: false,
      isError: false,
      data: {
        gameId: GAME_ID,
        isIndexed: false,
        documentCount: 0,
        coverageScore: 0,
        coverageLevel: 'None',
        suggestedQuestions: [],
      },
    });
    mockUseGamePdfs.mockReturnValue({ isLoading: false, isError: false, data: [] });
    const { container } = renderWithIntl(<KbHubContent gameId={GAME_ID} />);
    expect(container.querySelector('[data-slot="kb-hub-empty-state"]')).toBeInTheDocument();
  });

  // #1816 P3-7 Phase 2 — indexing-pending state surface.
  describe('indexing-pending state (#1816 P3-7 Phase 2)', () => {
    it('renders the indexing banner on HubDefault when pdfs present and isIndexed=false (F7 #1974: KbStatsCard no longer mounted on user surface)', () => {
      mockUseUserKbStatus.mockReturnValue({
        isLoading: false,
        isError: false,
        data: {
          gameId: GAME_ID,
          isIndexed: false, // BE has no chunks yet
          documentCount: 0,
          coverageScore: 0,
          coverageLevel: 'None',
          suggestedQuestions: [],
        },
      });
      mockUseGamePdfs.mockReturnValue({
        isLoading: false,
        isError: false,
        data: [pdfFixture({ id: 'p1' })], // PDF row visible
      });

      const { container } = renderWithIntl(<KbHubContent gameId={GAME_ID} />);

      // F7: KbStatsCard removed from `/library/[gameId]/kb` → its dedicated
      // indexing badge no longer appears. The HubDefault banner remains the
      // single source of truth on this surface.
      expect(
        container.querySelector('[data-slot="kb-hub-stats-indexing-badge"]')
      ).not.toBeInTheDocument();
      expect(
        container.querySelector('[data-slot="kb-hub-default-indexing-banner"]')
      ).toBeInTheDocument();
      // Audit-quoted IT copy still renders end-to-end (orchestrator → HubDefault).
      expect(screen.getAllByText('⏳ Indicizzazione in corso').length).toBeGreaterThanOrEqual(1);
    });

    it('does NOT render indexing badges when pdfs present and isIndexed=true', () => {
      mockUseUserKbStatus.mockReturnValue({
        isLoading: false,
        isError: false,
        data: {
          gameId: GAME_ID,
          isIndexed: true, // BE indexing complete
          documentCount: 2,
          coverageScore: 70,
          coverageLevel: 'Standard',
          suggestedQuestions: [],
        },
      });
      mockUseGamePdfs.mockReturnValue({
        isLoading: false,
        isError: false,
        data: [pdfFixture({ id: 'p1' })],
      });

      const { container } = renderWithIntl(<KbHubContent gameId={GAME_ID} />);

      expect(
        container.querySelector('[data-slot="kb-hub-stats-indexing-badge"]')
      ).not.toBeInTheDocument();
      expect(
        container.querySelector('[data-slot="kb-hub-default-indexing-banner"]')
      ).not.toBeInTheDocument();
    });

    it('does NOT render indexing badges when pdfs.length === 0 (empty state route)', () => {
      // Empty state takes precedence — the HubDefault + KbStatsCard are not
      // mounted at all, so neither badge slot exists in DOM.
      mockUseUserKbStatus.mockReturnValue({
        isLoading: false,
        isError: false,
        data: {
          gameId: GAME_ID,
          isIndexed: false,
          documentCount: 0,
          coverageScore: 0,
          coverageLevel: 'None',
          suggestedQuestions: [],
        },
      });
      mockUseGamePdfs.mockReturnValue({ isLoading: false, isError: false, data: [] });

      const { container } = renderWithIntl(<KbHubContent gameId={GAME_ID} />);

      expect(container.querySelector('[data-slot="kb-hub-empty-state"]')).toBeInTheDocument();
      expect(
        container.querySelector('[data-slot="kb-hub-stats-indexing-badge"]')
      ).not.toBeInTheDocument();
      expect(
        container.querySelector('[data-slot="kb-hub-default-indexing-banner"]')
      ).not.toBeInTheDocument();
    });
  });

  it('renders HubDefault + RaptorPanel when PDFs present (F7 #1974: KbStatsCard removed)', () => {
    mockUseUserKbStatus.mockReturnValue({
      isLoading: false,
      isError: false,
      data: {
        gameId: GAME_ID,
        isIndexed: true,
        documentCount: 2,
        coverageScore: 70,
        coverageLevel: 'Standard',
        suggestedQuestions: [],
      },
    });
    mockUseGamePdfs.mockReturnValue({
      isLoading: false,
      isError: false,
      data: [pdfFixture({ id: 'p1' }), pdfFixture({ id: 'p2', name: 'Scenario Book' })],
    });
    const { container } = renderWithIntl(<KbHubContent gameId={GAME_ID} />);
    expect(container.querySelector('[data-slot="kb-hub-hub-default"]')).toBeInTheDocument();
    // F7 #1974: KbStatsCard removed from `/library/[gameId]/kb` user surface
    // — the same data lives inside HubDefault's stats strip.
    expect(container.querySelector('[data-slot="kb-hub-stats-card"]')).not.toBeInTheDocument();
    expect(container.querySelector('[data-slot="kb-hub-raptor-panel"]')).toBeInTheDocument();
    expect(container.querySelectorAll('[data-slot="kb-hub-pdf-row"]')).toHaveLength(2);
  });

  describe('F6 #1974 — per-doc processing-state badges', () => {
    function withReadyStatus() {
      mockUseUserKbStatus.mockReturnValue({
        isLoading: false,
        isError: false,
        data: {
          gameId: GAME_ID,
          isIndexed: true,
          documentCount: 1,
          coverageScore: 70,
          coverageLevel: 'Standard',
          suggestedQuestions: [],
        },
      });
    }

    it('renders the "Ready" badge when BE ProcessingState=Ready', () => {
      withReadyStatus();
      mockUseGamePdfs.mockReturnValue({
        isLoading: false,
        isError: false,
        data: [pdfFixture({ id: 'p1', processingState: 'Ready' })],
      });
      const { container } = renderWithIntl(<KbHubContent gameId={GAME_ID} />);
      const badge = container.querySelector('[data-slot="kb-hub-pdf-status"]');
      expect(badge).toBeInTheDocument();
      expect(badge).toHaveAttribute('data-status', 'ready');
    });

    it('collapses BE transient phases (Pending|Uploading|Extracting|Chunking|Embedding|Indexing) to the "indexing" badge', () => {
      const phases = ['Pending', 'Uploading', 'Extracting', 'Chunking', 'Embedding', 'Indexing'];
      for (const phase of phases) {
        withReadyStatus();
        mockUseGamePdfs.mockReturnValue({
          isLoading: false,
          isError: false,
          data: [pdfFixture({ id: 'p1', processingState: phase })],
        });
        const { container, unmount } = renderWithIntl(<KbHubContent gameId={GAME_ID} />);
        const badge = container.querySelector('[data-slot="kb-hub-pdf-status"]');
        expect(badge, `phase=${phase}`).toBeInTheDocument();
        expect(badge, `phase=${phase}`).toHaveAttribute('data-status', 'indexing');
        unmount();
      }
    });

    it('renders the "Failed" badge when BE ProcessingState=Failed', () => {
      withReadyStatus();
      mockUseGamePdfs.mockReturnValue({
        isLoading: false,
        isError: false,
        data: [pdfFixture({ id: 'p1', processingState: 'Failed' })],
      });
      const { container } = renderWithIntl(<KbHubContent gameId={GAME_ID} />);
      const badge = container.querySelector('[data-slot="kb-hub-pdf-status"]');
      expect(badge).toBeInTheDocument();
      expect(badge).toHaveAttribute('data-status', 'failed');
    });

    it('defaults to the "indexing" badge for unknown BE states (forward-compat)', () => {
      withReadyStatus();
      mockUseGamePdfs.mockReturnValue({
        isLoading: false,
        isError: false,
        data: [pdfFixture({ id: 'p1', processingState: 'SomeNewPhaseTheBeAddsLater' })],
      });
      const { container } = renderWithIntl(<KbHubContent gameId={GAME_ID} />);
      const badge = container.querySelector('[data-slot="kb-hub-pdf-status"]');
      expect(badge).toBeInTheDocument();
      expect(badge).toHaveAttribute('data-status', 'indexing');
    });
  });

  describe('#4257 — la CTA di upload apre il caricamento del PDF', () => {
    const status = (documentCount: number) => ({
      isLoading: false,
      isError: false,
      refetch: vi.fn(),
      data: {
        gameId: GAME_ID,
        isIndexed: documentCount > 0,
        documentCount,
        coverageScore: 0,
        coverageLevel: 'None',
        suggestedQuestions: [],
      },
    });

    it('dallo stato vuoto: apre il modale per questo gioco, col suo titolo', () => {
      mockUseUserKbStatus.mockReturnValue(status(0));
      mockUseGamePdfs.mockReturnValue({
        isLoading: false,
        isError: false,
        data: [],
        refetch: vi.fn(),
      });
      renderWithIntl(<KbHubContent gameId={GAME_ID} />);
      expect(screen.queryByTestId('pdf-upload-modal')).not.toBeInTheDocument();

      fireEvent.click(screen.getByRole('button', { name: 'Carica primo documento' }));

      const modal = screen.getByTestId('pdf-upload-modal');
      expect(modal).toHaveAttribute('data-game-id', GAME_ID);
      expect(modal).toHaveAttribute('data-game-title', 'Catan');
    });

    it('con dei PDF: «+ Carica PDF» apre il modale, e un upload riuscito rilegge elenco e stato', () => {
      const statusQuery = status(1);
      const pdfsQuery = {
        isLoading: false,
        isError: false,
        data: [pdfFixture()],
        refetch: vi.fn(),
      };
      mockUseUserKbStatus.mockReturnValue(statusQuery);
      mockUseGamePdfs.mockReturnValue(pdfsQuery);
      renderWithIntl(<KbHubContent gameId={GAME_ID} />);

      fireEvent.click(screen.getByRole('button', { name: '+ Carica PDF' }));
      fireEvent.click(screen.getByRole('button', { name: 'upload-done' }));

      expect(pdfsQuery.refetch).toHaveBeenCalledTimes(1);
      expect(statusQuery.refetch).toHaveBeenCalledTimes(1);
    });

    it('chiudere il modale lo toglie', () => {
      mockUseUserKbStatus.mockReturnValue(status(0));
      mockUseGamePdfs.mockReturnValue({
        isLoading: false,
        isError: false,
        data: [],
        refetch: vi.fn(),
      });
      renderWithIntl(<KbHubContent gameId={GAME_ID} />);

      fireEvent.click(screen.getByRole('button', { name: 'Carica primo documento' }));
      fireEvent.click(screen.getByRole('button', { name: 'upload-close' }));

      expect(screen.queryByTestId('pdf-upload-modal')).not.toBeInTheDocument();
    });
  });

  // #5332: the server says who may rebuild the KB (the owner of a private game, the staff on a catalog game);
  // anyone else used to see the CTA and get a 403 toast.
  it.each([
    ['says no', false],
    ['says nothing', undefined],
  ])('hides the reindex-all CTA when the server %s', (_label, canReindex) => {
    mockUseUserKbStatus.mockReturnValue({
      isLoading: false,
      isError: false,
      data: {
        gameId: GAME_ID,
        isIndexed: true,
        documentCount: 1,
        coverageScore: 50,
        coverageLevel: 'Basic',
        suggestedQuestions: [],
        canReindex,
      },
    });
    mockUseGamePdfs.mockReturnValue({
      isLoading: false,
      isError: false,
      data: [pdfFixture()],
    });
    renderWithIntl(<KbHubContent gameId={GAME_ID} />);
    expect(screen.getByText('Rulebook v2')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Re-index all' })).not.toBeInTheDocument();
  });

  it('opens reindex modal when reindex-all CTA clicked', () => {
    mockUseUserKbStatus.mockReturnValue({
      isLoading: false,
      isError: false,
      data: {
        gameId: GAME_ID,
        isIndexed: true,
        documentCount: 1,
        coverageScore: 50,
        coverageLevel: 'Basic',
        suggestedQuestions: [],
        canReindex: true,
      },
    });
    mockUseGamePdfs.mockReturnValue({
      isLoading: false,
      isError: false,
      data: [pdfFixture()],
    });
    renderWithIntl(<KbHubContent gameId={GAME_ID} />);
    expect(document.querySelector('[data-slot="kb-hub-reindex-modal"]')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Re-index all' }));
    expect(document.querySelector('[data-slot="kb-hub-reindex-modal"]')).toBeInTheDocument();
  });

  it('triggers delete mutation when DeleteDialog confirmed', async () => {
    const deleteMutateAsync = vi.fn().mockResolvedValue({ outcome: 'deleted' });
    mockUseDeletePdf.mockReturnValue({ mutateAsync: deleteMutateAsync });
    mockUseUserKbStatus.mockReturnValue({
      isLoading: false,
      isError: false,
      data: {
        gameId: GAME_ID,
        isIndexed: true,
        documentCount: 1,
        coverageScore: 50,
        coverageLevel: 'Basic',
        suggestedQuestions: [],
      },
    });
    mockUseGamePdfs.mockReturnValue({
      isLoading: false,
      isError: false,
      data: [pdfFixture({ id: 'pdf-to-delete' })],
    });
    renderWithIntl(<KbHubContent gameId={GAME_ID} />);
    // Open actions menu by clicking the pdf row CTA
    fireEvent.click(screen.getByRole('button', { name: /Apri Rulebook v2/i }));
    // ActionsMenu open — click delete action via document (portal)
    const deleteAction = document.querySelector(
      '[data-slot="kb-hub-actions-menu-delete"]'
    ) as HTMLElement | null;
    expect(deleteAction).toBeInTheDocument();
    if (deleteAction) fireEvent.click(deleteAction);
    // DeleteDialog open — confirm
    const confirmBtn = document.querySelector(
      '[data-slot="kb-hub-delete-confirm"]'
    ) as HTMLButtonElement | null;
    expect(confirmBtn).toBeInTheDocument();
    if (confirmBtn) fireEvent.click(confirmBtn);
    await waitFor(() => expect(deleteMutateAsync).toHaveBeenCalledWith('pdf-to-delete'));
  });

  describe('esito della cancellazione di un PDF usato anche da altri giochi', () => {
    const CONFIRM = '[data-slot="kb-hub-delete-confirm"]';

    /** Monta la pagina con un PDF e porta il flusso fino al click su "conferma cancellazione". */
    const confirmDeleteWith = async (mutateAsync: ReturnType<typeof vi.fn>): Promise<void> => {
      mockUseDeletePdf.mockReturnValue({ mutateAsync });
      mockUseUserKbStatus.mockReturnValue({
        isLoading: false,
        isError: false,
        data: {
          gameId: GAME_ID,
          isIndexed: true,
          documentCount: 1,
          coverageScore: 50,
          coverageLevel: 'Basic',
          suggestedQuestions: [],
        },
      });
      mockUseGamePdfs.mockReturnValue({
        isLoading: false,
        isError: false,
        data: [pdfFixture({ id: 'pdf-shared' })],
      });
      renderWithIntl(<KbHubContent gameId={GAME_ID} />);
      fireEvent.click(screen.getByRole('button', { name: /Apri Rulebook v2/i }));
      const deleteAction = document.querySelector(
        '[data-slot="kb-hub-actions-menu-delete"]'
      ) as HTMLElement | null;
      expect(deleteAction).toBeInTheDocument();
      if (deleteAction) fireEvent.click(deleteAction);
      const confirmBtn = document.querySelector(CONFIRM) as HTMLButtonElement | null;
      expect(confirmBtn).toBeInTheDocument();
      if (confirmBtn) fireEvent.click(confirmBtn);
      await waitFor(() => expect(mutateAsync).toHaveBeenCalledWith('pdf-shared'));
    };

    it("dice che il PDF e' stato scollegato, non cancellato, quando l'esito e' unlinked", async () => {
      await confirmDeleteWith(vi.fn().mockResolvedValue({ outcome: 'unlinked' }));

      await waitFor(() =>
        expect(toast.info).toHaveBeenCalledWith('PDF scollegato da questo gioco, non cancellato')
      );
      expect(toast.error).not.toHaveBeenCalled();
      // L'operazione e' andata a buon fine: il dialog si chiude come dopo una cancellazione.
      await waitFor(() => expect(document.querySelector(CONFIRM)).not.toBeInTheDocument());
    });

    it("dice che il PDF non e' stato cancellato perche' lo usano altri giochi, quando l'esito e' kept", async () => {
      await confirmDeleteWith(vi.fn().mockResolvedValue({ outcome: 'kept' }));

      await waitFor(() =>
        expect(toast.info).toHaveBeenCalledWith('PDF non cancellato: lo usano altri giochi')
      );
      expect(toast.error).not.toHaveBeenCalled();
      await waitFor(() => expect(document.querySelector(CONFIRM)).not.toBeInTheDocument());
    });

    it("non aggiunge messaggi quando il PDF e' stato davvero cancellato", async () => {
      await confirmDeleteWith(vi.fn().mockResolvedValue({ outcome: 'deleted' }));

      await waitFor(() => expect(document.querySelector(CONFIRM)).not.toBeInTheDocument());
      expect(toast.info).not.toHaveBeenCalled();
      expect(toast.error).not.toHaveBeenCalled();
    });

    it("mostra l'errore e lascia il dialog aperto quando la chiamata fallisce", async () => {
      await confirmDeleteWith(vi.fn().mockRejectedValue(new Error('boom')));

      await waitFor(() => expect(toast.error).toHaveBeenCalledWith('Delete fallito'));
      expect(toast.info).not.toHaveBeenCalled();
      expect(document.querySelector(CONFIRM)).toBeInTheDocument();
    });
  });
});
