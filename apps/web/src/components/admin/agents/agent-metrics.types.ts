/**
 * Agent metrics types — Issue #3382: Agent Metrics Dashboard.
 *
 * `AgentMetrics` is the body of `GET /api/v1/admin/agents/metrics`, read by the
 * `/admin/agents/analytics` page. It used to live in
 * `app/(authenticated)/admin/agents/metrics/client.tsx`, a page component nothing mounted,
 * removed in #3954 together with the agents ranking, whose route the backend does not have.
 */

export interface AgentMetrics {
  totalInvocations: number;
  totalTokensUsed: number;
  totalCost: number;
  avgLatencyMs: number;
  avgConfidenceScore: number;
  userSatisfactionRate: number;
  topQueries: Array<{ query: string; count: number }>;
  costBreakdown: Array<{ category: string; cost: number; invocations: number; tokens: number }>;
  usageOverTime: Array<{ date: string; count: number; cost: number; tokens: number }>;
}
