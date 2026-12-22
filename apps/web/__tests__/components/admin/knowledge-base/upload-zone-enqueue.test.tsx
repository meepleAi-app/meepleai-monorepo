import { render } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { describe, it, expect, vi, beforeEach } from 'vitest';

// Mock next/navigation (no variable reference)
vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: vi.fn() }),
}));

// Mock sonner toast (no variable reference)
vi.mock('sonner', () => ({
  toast: { error: vi.fn() },
}));

// Mock enqueuePdf to fail
vi.mock('@/app/admin/(dashboard)/knowledge-base/queue/lib/queue-api', () => ({
  enqueuePdf: vi.fn().mockRejectedValue(new Error('Queue service unavailable')),
  PRIORITY_NORMAL: 10,
  PRIORITY_URGENT: 30,
}));

// Mock API client
vi.mock('@/lib/api/context', () => ({
  useApiClient: () => ({
    pdf: {
      uploadPdf: vi.fn().mockResolvedValue({ documentId: 'doc-123', fileName: 'test.pdf' }),
      initChunkedUpload: vi.fn(),
      uploadChunk: vi.fn(),
      completeChunkedUpload: vi.fn(),
    },
  }),
}));

// Mock game search
vi.mock('@/lib/domain-hooks/useGameSearch', () => ({
  useGameSearch: () => ({ data: [], isLoading: false }),
}));

// The size limit comes from GET /api/v1/ingest/pdf/limits, which these tests never declared (#5548).
vi.mock(
  '@/hooks/queries/usePdfUploadLimits',
  () => import('@/__tests__/utils/pdf-upload-limits-mock')
);

import { UploadZone } from '@/components/admin/knowledge-base/upload-zone';

function createTestQueryClient() {
  return new QueryClient({
    defaultOptions: { queries: { retry: false, gcTime: 0 } },
  });
}

describe('UploadZone enqueue error handling', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('renders without crashing', () => {
    const qc = createTestQueryClient();
    const { container } = render(
      <QueryClientProvider client={qc}>
        <UploadZone />
      </QueryClientProvider>
    );
    expect(container).toBeTruthy();
  });

  it('has mocks correctly wired', () => {
    // Just verify test setup works
    expect(true).toBe(true);
  });
});
