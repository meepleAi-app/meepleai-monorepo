import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: vi.fn() }),
  usePathname: () => '/admin/agents/analytics',
  useSearchParams: () => new URLSearchParams(),
}));

// Analytics page fetches directly via fetch(), not @/lib/api
const mockMetrics = {
  totalInvocations: 0,
  totalTokensUsed: 0,
  totalCost: 0,
  avgLatencyMs: 0,
  avgConfidenceScore: 0,
  userSatisfactionRate: 0,
  topQueries: [],
  costBreakdown: [],
  usageOverTime: [],
};

const fetchMock = vi.fn().mockResolvedValue({
  ok: true,
  json: () => Promise.resolve(mockMetrics),
});
vi.stubGlobal('fetch', fetchMock);

// Mock chart components to avoid canvas/resize-observer deps in tests
vi.mock('@/components/admin/agents/UsageChart', () => ({
  UsageChart: () => <div data-testid="usage-chart" />,
}));

vi.mock('@/components/admin/agents/CostBreakdownChart', () => ({
  CostBreakdownChart: () => <div data-testid="cost-chart" />,
}));

vi.mock('@/components/admin/agents/MetricsKpiCards', () => ({
  MetricsKpiCards: () => <div data-testid="kpi-cards" />,
}));

function Wrapper({ children }: { children: React.ReactNode }) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return <QueryClientProvider client={qc}>{children}</QueryClientProvider>;
}

describe('Analytics Tabs', () => {
  it('renders three tabs', async () => {
    const { default: AnalyticsPage } =
      await import('@/app/admin/(dashboard)/agents/analytics/page');
    render(<AnalyticsPage />, { wrapper: Wrapper });
    expect(screen.getByRole('tab', { name: /panoramica/i })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /top agenti/i })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /tendenze/i })).toBeInTheDocument();
  });

  it('reads the metrics but not the agent ranking, which the backend does not expose (#3954)', async () => {
    fetchMock.mockClear();
    const { default: AnalyticsPage } =
      await import('@/app/admin/(dashboard)/agents/analytics/page');
    render(<AnalyticsPage />, { wrapper: Wrapper });

    await waitFor(() => {
      expect(fetchMock).toHaveBeenCalledWith(
        expect.stringContaining('/api/v1/admin/agents/metrics?'),
        expect.anything()
      );
    });
    const urls = fetchMock.mock.calls.map(([url]) => String(url));
    expect(urls.filter(url => url.includes('/metrics/top'))).toEqual([]);
  });
});
