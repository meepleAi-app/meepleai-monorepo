'use client';

/**
 * Agent Analytics Page
 *
 * Displays real agent metrics from the API: KPI cards, usage chart,
 * cost breakdown, and top queries.
 *
 * #3954: the top agents table is gone. It read `GET /admin/agents/metrics/top`,
 * which the backend does not expose, so every load ended on the error card.
 */

import { useState, useMemo } from 'react';

import { useQuery } from '@tanstack/react-query';
import { format, subDays } from 'date-fns';
import { Target, BarChart3, TrendingUp, RefreshCw } from 'lucide-react';
import { useSearchParams } from 'next/navigation';

import type { AgentMetrics } from '@/components/admin/agents/agent-metrics.types';
import { CostBreakdownChart } from '@/components/admin/agents/CostBreakdownChart';
import { MetricsKpiCards } from '@/components/admin/agents/MetricsKpiCards';
import { UsageChart } from '@/components/admin/agents/UsageChart';
import { EmptyFeatureState } from '@/components/admin/EmptyFeatureState';
import { Badge } from '@/components/ui/data-display/badge';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/data-display/card';
import { Skeleton } from '@/components/ui/feedback/skeleton';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/navigation/tabs';
import { Button } from '@/components/ui/primitives/button';

// ============================================================================
// Types
// ============================================================================

type DateRange = '7d' | '30d' | '90d';

// ============================================================================
// API Functions
// ============================================================================

async function fetchAgentMetrics(startDate: string, endDate: string): Promise<AgentMetrics> {
  const params = new URLSearchParams({ startDate, endDate });
  const response = await fetch(`/api/v1/admin/agents/metrics?${params}`, {
    credentials: 'include',
  });

  if (!response.ok) {
    const error = new Error('Failed to fetch agent metrics');
    (error as Error & { status: number }).status = response.status;
    throw error;
  }

  return response.json();
}

// ============================================================================
// Component
// ============================================================================

export default function AgentAnalyticsPage() {
  const searchParams = useSearchParams();
  const defaultTab = searchParams.get('tab') ?? 'overview';

  const [dateRange, setDateRange] = useState<DateRange>('7d');

  // Calculate date range
  const { startDate, endDate } = useMemo(() => {
    const end = new Date();
    const days = dateRange === '7d' ? 7 : dateRange === '90d' ? 90 : 30;
    const start = subDays(end, days);
    return {
      startDate: format(start, 'yyyy-MM-dd'),
      endDate: format(end, 'yyyy-MM-dd'),
    };
  }, [dateRange]);

  const is404 = (err: unknown): boolean => {
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const e = err as any;
    return e?.status === 404 || e?.statusCode === 404;
  };

  // Fetch metrics
  const {
    data: metrics,
    isLoading: metricsLoading,
    error: metricsError,
    refetch: refetchMetrics,
  } = useQuery({
    queryKey: ['agentMetrics', startDate, endDate],
    queryFn: () => fetchAgentMetrics(startDate, endDate),
    staleTime: 60_000,
    retry: (failureCount, err) => {
      if (is404(err)) return false;
      return failureCount < 3;
    },
  });

  const handleRefresh = () => {
    refetchMetrics();
  };

  return (
    <div className="space-y-6">
      {/* Page Header with Date Range */}
      <div className="flex items-center justify-between flex-wrap gap-4">
        <div>
          <h1 className="text-2xl font-bold tracking-tight text-foreground">Analisi Agenti</h1>
          <p className="text-sm text-muted-foreground mt-1">
            Monitora performance e costi degli agenti AI
          </p>
        </div>
        <div className="flex items-center gap-2">
          {(['7d', '30d', '90d'] as const).map(range => (
            <button
              key={range}
              onClick={() => setDateRange(range)}
              className={`px-4 py-2 rounded-lg font-semibold transition-all ${
                dateRange === range
                  ? 'bg-amber-100 dark:bg-amber-900/30 text-amber-900 dark:text-amber-300'
                  : 'bg-white/80 dark:bg-zinc-800/80 hover:bg-white dark:hover:bg-zinc-800 text-gray-700 dark:text-zinc-300 font-medium'
              }`}
            >
              {range}
            </button>
          ))}
          <Button variant="outline" size="icon" onClick={handleRefresh}>
            <RefreshCw className="h-4 w-4" />
          </Button>
        </div>
      </div>

      {/* 404 Fallback — endpoint not implemented */}
      {is404(metricsError) && (
        <EmptyFeatureState
          title="Funzionalità non disponibile"
          description="Endpoint agent analytics non ancora implementato nel backend."
        />
      )}

      {/* Error State */}
      {!is404(metricsError) && metricsError && (
        <Card className="border-destructive">
          <CardContent className="py-4 flex items-center justify-between gap-4">
            <p className="text-destructive-text text-sm">
              Impossibile caricare le metriche. Riprova.
            </p>
            <Button variant="outline" size="sm" onClick={handleRefresh}>
              <RefreshCw className="h-4 w-4 mr-2" />
              Riprova
            </Button>
          </CardContent>
        </Card>
      )}

      {/* Tabbed Content */}
      <Tabs defaultValue={defaultTab}>
        <TabsList>
          <TabsTrigger value="overview">Panoramica</TabsTrigger>
          <TabsTrigger value="top-agents">Top Agenti</TabsTrigger>
          <TabsTrigger value="trends">Tendenze</TabsTrigger>
        </TabsList>

        {/* Overview Tab: KPI cards + usage/cost charts */}
        <TabsContent value="overview" className="space-y-6 mt-6">
          {/* KPI Cards */}
          <MetricsKpiCards metrics={metrics} isLoading={metricsLoading} />

          {/* Charts Row */}
          <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
            {/* Usage Over Time */}
            <Card>
              <CardHeader>
                <CardTitle className="flex items-center gap-2 text-sm font-semibold">
                  <TrendingUp className="h-4 w-4 text-blue-500" />
                  Utilizzo nel Tempo
                </CardTitle>
              </CardHeader>
              <CardContent>
                {metricsLoading ? (
                  <Skeleton className="h-64 w-full" />
                ) : metrics?.usageOverTime ? (
                  <UsageChart data={metrics.usageOverTime} />
                ) : (
                  <div className="flex h-64 items-center justify-center text-muted-foreground">
                    Nessun dato disponibile
                  </div>
                )}
              </CardContent>
            </Card>

            {/* Cost Breakdown */}
            <Card>
              <CardHeader>
                <CardTitle className="flex items-center gap-2 text-sm font-semibold">
                  <BarChart3 className="h-4 w-4 text-emerald-500" />
                  Costi per Modello
                </CardTitle>
              </CardHeader>
              <CardContent>
                {metricsLoading ? (
                  <Skeleton className="h-64 w-full" />
                ) : metrics?.costBreakdown ? (
                  <CostBreakdownChart data={metrics.costBreakdown} />
                ) : (
                  <div className="flex h-64 items-center justify-center text-muted-foreground">
                    Nessun dato disponibile
                  </div>
                )}
              </CardContent>
            </Card>
          </div>
        </TabsContent>

        {/* Top Agents Tab: top queries (the agents table went with its missing route, #3954) */}
        <TabsContent value="top-agents" className="space-y-6 mt-6">
          {/* Top Queries */}
          {metrics?.topQueries && metrics.topQueries.length > 0 && (
            <Card>
              <CardHeader>
                <CardTitle className="flex items-center gap-2 text-sm font-semibold">
                  <Target className="h-4 w-4 text-amber-500" />
                  Top Queries
                </CardTitle>
              </CardHeader>
              <CardContent>
                <div className="space-y-2">
                  {metrics.topQueries.map((query, idx) => (
                    <div
                      key={idx}
                      className="flex items-center justify-between rounded-lg border p-3"
                    >
                      <span className="truncate text-sm">{query.query}</span>
                      <Badge variant="secondary">{query.count}</Badge>
                    </div>
                  ))}
                </div>
              </CardContent>
            </Card>
          )}
        </TabsContent>

        {/* Trends Tab: date range selector + placeholder */}
        <TabsContent value="trends" className="mt-6">
          <EmptyFeatureState
            title="Trends in arrivo"
            description="Analisi storica delle esecuzioni RAG — visualizzazione delle tendenze nel tempo in sviluppo."
          />
        </TabsContent>
      </Tabs>
    </div>
  );
}
