/* eslint-disable local/no-hardcoded-color-utility -- admin tools chrome: text-white / button color on style-prop colored bg or admin-decorative inline gradient. DS-13d admin scope (--admin-* decision deferred to DS-15). */
'use client';

/**
 * Claims viewer for the M1.2 admin Mechanic Extractor page (ISSUE-584).
 *
 * Endpoints consumed (admin-only):
 *   GET  /admin/mechanic-analyses/{id}/claims                         → list
 *   POST /admin/mechanic-analyses/{id}/claims/{claimId}/approve       → single
 *   POST /admin/mechanic-analyses/{id}/claims/{claimId}/reject        → single + note
 *   POST /admin/mechanic-analyses/{id}/claims/bulk-approve            → batch
 *   POST /admin/mechanic-analyses/{id}/claims/bulk-reject             → batch + reason (#526 ME-M1.4 AC-3)
 *
 * Lifecycle invariant (AC-10): the parent analysis can only be promoted to
 * Published once **every** claim is Approved. The viewer surfaces totals so
 * reviewers know what blocks the Approve action on the parent.
 */

import React, { useMemo, useState } from 'react';

import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { CheckIcon, ChevronDownIcon, ChevronRightIcon, Loader2Icon, XIcon } from 'lucide-react';

import { PdfQuoteHighlighter } from '@/components/pdf/PdfQuoteHighlighter';
import { Badge } from '@/components/ui/data-display/badge';
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from '@/components/ui/overlays/select';
import { Button } from '@/components/ui/primitives/button';
import { createAdminClient } from '@/lib/api/clients/adminClient';
import { HttpClient } from '@/lib/api/core/httpClient';
import {
  MECHANIC_CLAIM_STATUS_LABELS,
  MECHANIC_SECTION_DISPLAY_ORDER,
  MECHANIC_SECTION_LABELS,
  MechanicClaimStatus,
  type MechanicClaimDto,
  type MechanicClaimStructureDto,
  type MechanicClaimValidationDto,
} from '@/lib/api/schemas/mechanic-analyses.schemas';

import { ApproveClaimDialog } from './ApproveClaimDialog';
import { BulkActionDialog } from './BulkActionDialog';
import { RejectClaimDialog } from './RejectClaimDialog';

const httpClient = new HttpClient();
const adminClient = createAdminClient({ httpClient });

/** Word threshold above which a citation quote is considered "long" (#526 ME-M1.4 AC-3, ADR-051 T1). */
/** Claims carrying a real T2 (long-verbatim) guardrail FAIL (#2782 FU-1). */
function claimsFailingT2(claims: MechanicClaimDto[]): MechanicClaimDto[] {
  return claims.filter(c => c.validations.some(v => v.rule === 'T2' && v.outcome === 'fail'));
}

type BulkActionKind = 'approve-pending' | 'reject-all-failing-T2';

const CLAIM_STATUS_BADGE_CLASS: Record<number, string> = {
  [MechanicClaimStatus.Pending]: 'bg-amber-100 text-amber-800 border-amber-300',
  [MechanicClaimStatus.Approved]: 'bg-green-100 text-green-800 border-green-300',
  [MechanicClaimStatus.Rejected]: 'bg-rose-100 text-rose-800 border-rose-300',
};

/** Per-rule (T1-T4) template validation badge styling (#526 ME-M1.4 AC-1). */
const VALIDATION_BADGE_CLASS: Record<string, string> = {
  pass: 'bg-green-100 text-green-800 border-green-300',
  fail: 'bg-rose-100 text-rose-800 border-rose-300',
  notRun: 'bg-slate-100 text-slate-600 border-slate-300',
};

/**
 * #539: human-readable ADR-051 guardrail taxonomy. Drives the per-badge tooltip and the
 * "Cosa sono i badge" legend so reviewers understand what each T-rule checks.
 */
export const GUARDRAIL_DESCRIPTIONS: Record<string, { label: string; desc: string }> = {
  T1: {
    label: 'T1 · Quote cap',
    desc: 'Ogni citazione (quote) deve essere breve (≤ N parole): nessuna copia verbatim lunga.',
  },
  T2: {
    label: 'T2 · No long-verbatim',
    desc: 'Il testo del claim non deve ricopiare alla lettera lunghe sequenze del regolamento (anti-plagio / tutela IP).',
  },
  T3a: {
    label: 'T3a · Citazione presente',
    desc: 'Ogni affermazione deve portare almeno una citazione della fonte.',
  },
  T3b: {
    label: 'T3b · Grounding semantico',
    desc: 'Il claim deve essere semanticamente coerente col chunk citato (similarità coseno sopra soglia).',
  },
  T4: {
    label: 'T4 · Pagina/substring',
    desc: 'La pagina citata deve esistere nel PDF e la quote deve essere un estratto reale di quella pagina.',
  },
  T5: {
    label: 'T5 · Struttura',
    desc: 'Kind/Priority/Overrides/Trigger coerenti: ordinali validi, nessun ciclo, eccezioni legate a una regola o a un trigger.',
  },
};

/**
 * Renders one Badge per template validation rule (T1-T4) with pass/fail/notRun
 * styling. Exported for direct unit testing and reuse across claim rows.
 */
export function ValidationBadges({
  validations,
}: {
  validations: MechanicClaimValidationDto[];
}): React.JSX.Element | null {
  if (!validations || validations.length === 0) return null;
  return (
    <span className="flex flex-wrap gap-1" data-testid="claim-validation-badges">
      {validations.map(v => (
        <Badge
          key={v.rule}
          variant="outline"
          className={VALIDATION_BADGE_CLASS[v.outcome] ?? VALIDATION_BADGE_CLASS.notRun}
          data-testid={`claim-validation-badge-${v.rule}`}
          aria-label={`${v.rule} ${v.outcome}${v.score != null ? ` score ${v.score.toFixed(2)}` : ''}${v.message ? `: ${v.message}` : ''}`}
          title={`${GUARDRAIL_DESCRIPTIONS[v.rule]?.label ?? v.rule} — ${GUARDRAIL_DESCRIPTIONS[v.rule]?.desc ?? ''}\nEsito: ${v.outcome}${v.score != null ? ` (score ${v.score.toFixed(2)})` : ''}${v.message ? `\n${v.message}` : ''}`}
        >
          {v.outcome === 'pass' ? '✓' : v.outcome === 'fail' ? '✗' : '—'} {v.rule}
        </Badge>
      ))}
    </span>
  );
}

/**
 * #539: expandable legend explaining the T1-T4 guardrails + how claims are produced.
 * Rendered once above the claim list so reviewers understand the ✓/✗/— badges.
 */
export function ValidationLegend(): React.JSX.Element {
  return (
    <details className="rounded-md border border-border bg-muted/40 p-3 text-xs dark:border-zinc-700 dark:bg-zinc-800/40">
      <summary className="cursor-pointer font-medium text-foreground">
        Cosa sono i badge T1–T4? (guardrail di qualità)
      </summary>
      <p className="mt-2 text-muted-foreground">
        Ogni sezione è generata dall&apos;LLM come JSON (affermazioni + citazioni); una catena di
        guardrail valida poi ogni claim. Esito badge: <span className="font-medium">✓</span>{' '}
        superato
        {' · '}
        <span className="font-medium">✗</span> fallito
        {' · '}
        <span className="font-medium">—</span> non eseguito.
      </p>
      <ul className="mt-2 space-y-1">
        {Object.values(GUARDRAIL_DESCRIPTIONS).map(g => (
          <li key={g.label}>
            <span className="font-medium text-foreground">{g.label}</span>{' '}
            <span className="text-muted-foreground">— {g.desc}</span>
          </li>
        ))}
      </ul>
    </details>
  );
}

interface ClaimsSectionProps {
  analysisId: string;
  /**
   * When false, the section is rendered as a small note instead of the table.
   * Used for terminal states where claims are still useful read-only context.
   */
  isClaimsActionable?: boolean;
  /**
   * Source PDF id (#526 ME-M1.4 AC-2). When present, citation rows become
   * clickable buttons that open {@link PdfQuoteHighlighter} at the cited
   * page/quote; when absent, citations render as plain read-only text.
   */
  pdfDocumentId?: string;
}

interface CitationTarget {
  documentId: string;
  page: number;
  quote: string;
}

export function ClaimsSection({
  analysisId,
  isClaimsActionable = true,
  pdfDocumentId,
}: ClaimsSectionProps): React.JSX.Element {
  const queryClient = useQueryClient();
  const [actionError, setActionError] = useState<string | null>(null);
  // Separate channel for success-with-skipped (amber) so we don't conflate it
  // with hard failures (rose) — spec-panel P1 fix.
  const [actionWarning, setActionWarning] = useState<string | null>(null);
  const [approveTarget, setApproveTarget] = useState<MechanicClaimDto | null>(null);
  const [rejectTarget, setRejectTarget] = useState<MechanicClaimDto | null>(null);
  const [pendingClaimId, setPendingClaimId] = useState<string | null>(null);
  const [citationTarget, setCitationTarget] = useState<CitationTarget | null>(null);
  const [bulkAction, setBulkAction] = useState<BulkActionKind | null>(null);

  const claimsQuery = useQuery({
    queryKey: ['mechanic-analysis', analysisId, 'claims'],
    queryFn: () => adminClient.getMechanicAnalysisClaims(analysisId),
    enabled: !!analysisId,
    staleTime: 5_000,
  });

  const claims = useMemo<MechanicClaimDto[]>(() => claimsQuery.data ?? [], [claimsQuery.data]);

  const stats = useMemo(() => {
    let pending = 0;
    let approved = 0;
    let rejected = 0;
    for (const c of claims) {
      if (c.status === MechanicClaimStatus.Pending) pending++;
      else if (c.status === MechanicClaimStatus.Approved) approved++;
      else if (c.status === MechanicClaimStatus.Rejected) rejected++;
    }
    return { pending, approved, rejected, total: claims.length };
  }, [claims]);

  const grouped = useMemo(() => {
    const map = new Map<number, MechanicClaimDto[]>();
    for (const c of claims) {
      const key = Number(c.section);
      const arr = map.get(key) ?? [];
      arr.push(c);
      map.set(key, arr);
    }
    // Section ordering by logical display order (v1.1.0: Setup/Components float up near the top,
    // since their enum values are append-only 6/7); claims by displayOrder within.
    const orderedKeys = Array.from(map.keys()).sort(
      (a, b) => (MECHANIC_SECTION_DISPLAY_ORDER[a] ?? a) - (MECHANIC_SECTION_DISPLAY_ORDER[b] ?? b)
    );
    return orderedKeys.map(section => ({
      section,
      claims: (map.get(section) ?? []).slice().sort((a, b) => a.displayOrder - b.displayOrder),
    }));
  }, [claims]);

  const invalidateClaimsAndStatus = () => {
    queryClient.invalidateQueries({ queryKey: ['mechanic-analysis', analysisId, 'claims'] });
    // Status carries `claimsCount`; refetch in case approval flipped section run summaries.
    queryClient.invalidateQueries({ queryKey: ['mechanic-analysis', analysisId] });
  };

  const approveSiblings = useMemo(
    () =>
      approveTarget
        ? claims.filter(c => c.id !== approveTarget.id).map(c => ({ id: c.id, text: c.text }))
        : [],
    [claims, approveTarget]
  );

  const approveMutation = useMutation({
    mutationFn: ({
      claimId,
      note,
      structure,
    }: {
      claimId: string;
      note?: string;
      structure?: MechanicClaimStructureDto;
    }) => adminClient.approveMechanicClaim(analysisId, claimId, note || undefined, structure),
    onMutate: ({ claimId }) => setPendingClaimId(claimId),
    onSuccess: () => {
      setActionError(null);
      setActionWarning(null);
      setApproveTarget(null);
      invalidateClaimsAndStatus();
    },
    onError: (err: unknown) => {
      setActionError(err instanceof Error ? err.message : 'Failed to approve claim');
    },
    onSettled: () => setPendingClaimId(null),
  });

  const rejectMutation = useMutation({
    mutationFn: ({ claimId, note }: { claimId: string; note: string }) =>
      adminClient.rejectMechanicClaim(analysisId, claimId, { note }),
    onMutate: ({ claimId }) => setPendingClaimId(claimId),
    onSuccess: () => {
      setActionError(null);
      setActionWarning(null);
      setRejectTarget(null);
      invalidateClaimsAndStatus();
    },
    onError: (err: unknown) => {
      setActionError(err instanceof Error ? err.message : 'Failed to reject claim');
    },
    onSettled: () => setPendingClaimId(null),
  });

  const bulkApproveMutation = useMutation({
    mutationFn: () => adminClient.bulkApproveMechanicClaims(analysisId),
    onSuccess: result => {
      setActionError(null);
      // Partial success: report skipped-rejected as a warning (amber), not error (rose).
      if (result.skippedRejectedCount > 0) {
        setActionWarning(
          `Bulk approve completed: ${result.approvedCount} approved, ` +
            `${result.skippedRejectedCount} rejected claim(s) skipped — re-approve them ` +
            `individually to clear the lifecycle block.`
        );
      } else {
        setActionWarning(null);
      }
      invalidateClaimsAndStatus();
    },
    onError: (err: unknown) => {
      setActionError(err instanceof Error ? err.message : 'Bulk approve failed');
    },
    onSettled: () => setBulkAction(null),
  });

  const bulkRejectMutation = useMutation({
    mutationFn: (vars: { claimIds: string[]; reason: string }) =>
      adminClient.bulkRejectMechanicClaims(analysisId, vars),
    onSuccess: result => {
      setActionError(null);
      // Partial success: report skipped-already-rejected as a warning (amber), not error (rose).
      if (result.skippedAlreadyRejectedCount > 0) {
        setActionWarning(
          `Bulk reject completed: ${result.rejectedCount} rejected, ` +
            `${result.skippedAlreadyRejectedCount} already-rejected claim(s) skipped.`
        );
      } else {
        setActionWarning(null);
      }
      invalidateClaimsAndStatus();
    },
    onError: (err: unknown) => {
      setActionError(err instanceof Error ? err.message : 'Bulk reject failed');
    },
    onSettled: () => setBulkAction(null),
  });

  const pendingClaims = useMemo(
    () => claims.filter(c => c.status === MechanicClaimStatus.Pending),
    [claims]
  );
  const failingT2Claims = useMemo(() => claimsFailingT2(claims), [claims]);

  const bulkActionTargets = bulkAction === 'approve-pending' ? pendingClaims : failingT2Claims;
  const bulkActionTitle =
    bulkAction === 'approve-pending'
      ? 'Approve all pending claims?'
      : 'Reject claims that failed the T2 guardrail?';

  const handleBulkActionConfirm = () => {
    if (bulkAction === 'approve-pending') {
      bulkApproveMutation.mutate();
    } else if (bulkAction === 'reject-all-failing-T2') {
      bulkRejectMutation.mutate({
        claimIds: bulkActionTargets.map(c => c.id),
        reason: 'Claim ha fallito il guardrail T2 (long-verbatim) — rifiuto bulk (#2782).',
      });
    }
  };

  if (claimsQuery.isLoading) {
    return (
      <div
        className="rounded-md border border-border p-3 text-sm text-muted-foreground dark:border-zinc-700"
        data-testid="claims-loading"
      >
        <Loader2Icon className="mr-2 inline h-4 w-4 animate-spin" />
        Loading claims…
      </div>
    );
  }

  if (claimsQuery.isError) {
    return (
      <div
        className="rounded-md border border-rose-300 bg-rose-50 p-3 text-sm text-rose-800"
        data-testid="claims-load-error"
      >
        Failed to load claims:{' '}
        {claimsQuery.error instanceof Error ? claimsQuery.error.message : 'unknown error'}
      </div>
    );
  }

  if (claims.length === 0) {
    // Parent gates this section on `status.claimsCount > 0`, so an empty list
    // here is a transient state (status cached, claims not yet refetched) —
    // neutral wording avoids implying "extraction still running".
    return (
      <div
        className="rounded-md border border-border bg-muted p-3 text-sm text-muted-foreground dark:border-zinc-700 dark:bg-zinc-900"
        data-testid="claims-empty"
      >
        No claims to display.
      </div>
    );
  }

  const isBulkActionPending = bulkApproveMutation.isPending || bulkRejectMutation.isPending;

  return (
    <div className="space-y-3" data-testid="claims-section">
      {/* Header / stats */}
      <div className="flex flex-wrap items-center justify-between gap-2 border-t border-border pt-3 dark:border-zinc-700">
        <div>
          <h3 className="text-sm font-medium">Claims ({stats.total})</h3>
          <p className="text-xs text-muted-foreground">
            <span className="text-amber-700">Pending: {stats.pending}</span>
            {' · '}
            <span className="text-green-700">Approved: {stats.approved}</span>
            {' · '}
            <span className="text-rose-700">Rejected: {stats.rejected}</span>
          </p>
          {stats.rejected > 0 && (
            <p className="mt-1 text-xs text-rose-700" data-testid="claims-ac10-warning">
              ⚠ {stats.rejected} rejected claim(s) block analysis approval (AC-10). Re-approve them
              to clear the block.
            </p>
          )}
        </div>
        {isClaimsActionable && (
          <Select
            value=""
            onValueChange={value => setBulkAction(value as BulkActionKind)}
            disabled={isBulkActionPending}
          >
            <SelectTrigger className="w-64" data-testid="bulk-action-select">
              <SelectValue placeholder="Bulk action…" />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value="approve-pending" disabled={pendingClaims.length === 0}>
                Approve all pending ({pendingClaims.length})
              </SelectItem>
              <SelectItem value="reject-all-failing-T2" disabled={failingT2Claims.length === 0}>
                Reject all failing T2 ({failingT2Claims.length})
              </SelectItem>
            </SelectContent>
          </Select>
        )}
      </div>

      <ValidationLegend />

      {actionError && (
        <div
          className="rounded-md border border-rose-300 bg-rose-50 p-2 text-xs text-rose-800"
          data-testid="claims-action-error"
        >
          {actionError}
        </div>
      )}

      {actionWarning && (
        <div
          className="rounded-md border border-amber-300 bg-amber-50 p-2 text-xs text-amber-900"
          data-testid="claims-action-warning"
        >
          {actionWarning}
        </div>
      )}

      {/* Grouped tables */}
      <div className="space-y-4">
        {grouped.map(({ section, claims: sectionClaims }) => (
          <SectionGroup
            key={section}
            section={section}
            claims={sectionClaims}
            isActionable={isClaimsActionable}
            pendingClaimId={pendingClaimId}
            pdfDocumentId={pdfDocumentId}
            onApprove={claim => setApproveTarget(claim)}
            onReject={claim => setRejectTarget(claim)}
            onOpenCitation={setCitationTarget}
          />
        ))}
      </div>

      <ApproveClaimDialog
        open={!!approveTarget}
        onOpenChange={open => {
          if (!open) setApproveTarget(null);
        }}
        onConfirm={(note, structure) => {
          if (!approveTarget) return;
          approveMutation.mutate({ claimId: approveTarget.id, note, structure });
        }}
        isPending={approveMutation.isPending}
        claimPreview={approveTarget ? truncate(approveTarget.text, 120) : undefined}
        validations={approveTarget?.validations}
        claim={approveTarget ?? undefined}
        siblings={approveSiblings}
      />

      <RejectClaimDialog
        open={!!rejectTarget}
        onOpenChange={open => {
          if (!open) setRejectTarget(null);
        }}
        onConfirm={note => {
          if (!rejectTarget) return;
          rejectMutation.mutate({ claimId: rejectTarget.id, note });
        }}
        isPending={rejectMutation.isPending}
        claimPreview={rejectTarget ? truncate(rejectTarget.text, 120) : undefined}
      />

      <BulkActionDialog
        open={!!bulkAction}
        onOpenChange={open => {
          if (!open) setBulkAction(null);
        }}
        title={bulkActionTitle}
        count={bulkActionTargets.length}
        onConfirm={handleBulkActionConfirm}
        isPending={isBulkActionPending}
      />

      {citationTarget && (
        <PdfQuoteHighlighter
          open={!!citationTarget}
          onOpenChange={open => {
            if (!open) setCitationTarget(null);
          }}
          documentId={citationTarget.documentId}
          page={citationTarget.page}
          quote={citationTarget.quote}
        />
      )}
    </div>
  );
}

interface SectionGroupProps {
  section: number;
  claims: MechanicClaimDto[];
  isActionable: boolean;
  pendingClaimId: string | null;
  pdfDocumentId?: string;
  onApprove: (claim: MechanicClaimDto) => void;
  onReject: (claim: MechanicClaimDto) => void;
  onOpenCitation: (target: CitationTarget) => void;
}

function SectionGroup({
  section,
  claims,
  isActionable,
  pendingClaimId,
  pdfDocumentId,
  onApprove,
  onReject,
  onOpenCitation,
}: SectionGroupProps): React.JSX.Element {
  const [expanded, setExpanded] = useState(true);
  const label = MECHANIC_SECTION_LABELS[section] ?? `Section ${section}`;
  const pendingCount = claims.filter(c => c.status === MechanicClaimStatus.Pending).length;

  return (
    <div className="rounded-md border border-border dark:border-zinc-700">
      <button
        type="button"
        onClick={() => setExpanded(v => !v)}
        className="flex w-full items-center justify-between gap-2 bg-muted px-3 py-2 text-left text-sm dark:bg-zinc-900"
        data-testid={`claims-section-header-${section}`}
      >
        <span className="flex items-center gap-2 font-medium">
          {expanded ? (
            <ChevronDownIcon className="h-4 w-4" />
          ) : (
            <ChevronRightIcon className="h-4 w-4" />
          )}
          {label} <span className="text-muted-foreground">({claims.length})</span>
        </span>
        {pendingCount > 0 && (
          <Badge variant="outline" className="border-amber-300 bg-amber-50 text-amber-800">
            {pendingCount} pending
          </Badge>
        )}
      </button>
      {expanded && (
        <ul className="divide-y divide-slate-200 dark:divide-zinc-700">
          {claims.map(claim => (
            <ClaimRow
              key={claim.id}
              claim={claim}
              isActionable={isActionable}
              isPending={pendingClaimId === claim.id}
              pdfDocumentId={pdfDocumentId}
              onApprove={() => onApprove(claim)}
              onReject={() => onReject(claim)}
              onOpenCitation={onOpenCitation}
            />
          ))}
        </ul>
      )}
    </div>
  );
}

interface ClaimRowProps {
  claim: MechanicClaimDto;
  isActionable: boolean;
  isPending: boolean;
  pdfDocumentId?: string;
  onApprove: () => void;
  onReject: () => void;
  onOpenCitation: (target: CitationTarget) => void;
}

/**
 * Threshold above which a claim's text is considered "long" and gets clamped
 * to 3 lines with a Show more/Show less toggle (spec-panel gap #6 — keeps
 * action buttons close to the row content even when extractors return a
 * paragraph-length claim sentence).
 */
const LONG_CLAIM_THRESHOLD = 240;

function ClaimRow({
  claim,
  isActionable,
  isPending,
  pdfDocumentId,
  onApprove,
  onReject,
  onOpenCitation,
}: ClaimRowProps): React.JSX.Element {
  const [showCitations, setShowCitations] = useState(false);
  const [textExpanded, setTextExpanded] = useState(false);
  const status = Number(claim.status);
  const canActPerStatus =
    status === MechanicClaimStatus.Pending || status === MechanicClaimStatus.Rejected;
  // Pending → Approve+Reject; Rejected → Approve only (recovers from a wrong reject);
  // Approved → no actions (idempotent re-approve adds noise without value).
  const canApprove = isActionable && canActPerStatus && !isPending;
  const canReject = isActionable && status === MechanicClaimStatus.Pending && !isPending;
  const triggerSummary = claim.trigger
    ? [claim.trigger.phase, claim.trigger.action, claim.trigger.component]
        .filter(part => part && part.trim() !== '')
        .join(' / ')
    : '';
  const isLongText = claim.text.length > LONG_CLAIM_THRESHOLD;
  const clampClass = isLongText && !textExpanded ? 'line-clamp-3' : '';

  return (
    <li className="space-y-2 px-3 py-2 text-sm" data-testid={`claim-row-${claim.id}`}>
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div className="min-w-0 flex-1">
          <p className={`break-words ${clampClass}`.trim()} data-testid={`claim-text-${claim.id}`}>
            {claim.text}
          </p>
          <div
            className="mt-1 flex flex-wrap items-center gap-1"
            data-testid={`claim-structure-${claim.id}`}
          >
            <Badge variant="outline">{claim.kind}</Badge>
            <Badge variant="outline">{claim.priority}</Badge>
            {triggerSummary && (
              <span className="text-xs text-muted-foreground">quando: {triggerSummary}</span>
            )}
            {claim.overrides.length > 0 && (
              <span className="text-xs">sovrascrive {claim.overrides.length} claim</span>
            )}
          </div>
          {isLongText && (
            <button
              type="button"
              onClick={() => setTextExpanded(v => !v)}
              className="mt-1 text-xs text-sky-700 hover:underline"
              data-testid={`claim-expand-${claim.id}`}
            >
              {textExpanded ? 'Show less' : 'Show more'}
            </button>
          )}
          {claim.rejectionNote && (
            <p
              className="mt-1 rounded border border-rose-200 bg-rose-50 p-1 text-xs text-rose-800 break-words"
              data-testid={`claim-rejection-note-${claim.id}`}
            >
              <strong>Rejection:</strong> {claim.rejectionNote}
            </p>
          )}
          {claim.reviewNote && (
            <p
              className="mt-1 rounded border border-green-200 bg-green-50 p-1 text-xs text-green-800 break-words"
              data-testid={`claim-review-note-${claim.id}`}
            >
              <strong>Note:</strong> {claim.reviewNote}
            </p>
          )}
        </div>
        <div className="flex flex-shrink-0 flex-wrap items-center gap-2">
          <ValidationBadges validations={claim.validations} />
          <Badge
            variant="outline"
            className={CLAIM_STATUS_BADGE_CLASS[status] ?? ''}
            data-testid={`claim-status-${claim.id}`}
          >
            {MECHANIC_CLAIM_STATUS_LABELS[status] ?? String(status)}
          </Badge>
          {canApprove && (
            <Button
              variant="outline"
              size="sm"
              onClick={onApprove}
              disabled={!canApprove}
              className="border-green-300 text-green-800 hover:bg-green-50 dark:text-green-300 dark:hover:bg-green-950"
              data-testid={`claim-approve-${claim.id}`}
            >
              {isPending ? (
                <Loader2Icon className="mr-1 h-3 w-3 animate-spin" />
              ) : (
                <CheckIcon className="mr-1 h-3 w-3" />
              )}
              Approve
            </Button>
          )}
          {canReject && (
            <Button
              variant="outline"
              size="sm"
              onClick={onReject}
              disabled={!canReject}
              className="border-rose-300 text-rose-800 hover:bg-rose-50 dark:text-rose-300 dark:hover:bg-rose-950"
              data-testid={`claim-reject-${claim.id}`}
            >
              <XIcon className="mr-1 h-3 w-3" />
              Reject
            </Button>
          )}
        </div>
      </div>
      {claim.citations.length > 0 && (
        <div>
          <button
            type="button"
            onClick={() => setShowCitations(v => !v)}
            className="text-xs text-sky-700 hover:underline"
            data-testid={`claim-citations-toggle-${claim.id}`}
          >
            {showCitations ? 'Hide' : 'Show'} {claim.citations.length} citation
            {claim.citations.length === 1 ? '' : 's'}
          </button>
          {showCitations && (
            <ul className="mt-1 space-y-1 border-l-2 border-sky-200 pl-3 text-xs">
              {claim.citations.map(c => (
                <li key={c.id} className="text-muted-foreground">
                  {pdfDocumentId ? (
                    <button
                      type="button"
                      className="text-left hover:underline"
                      onClick={() =>
                        onOpenCitation({
                          documentId: pdfDocumentId,
                          page: c.pdfPage,
                          quote: c.quote,
                        })
                      }
                      data-testid={`claim-citation-open-${c.id}`}
                    >
                      <span className="font-medium text-foreground">p.{c.pdfPage}</span> — &ldquo;
                      {c.quote}&rdquo;
                    </button>
                  ) : (
                    <>
                      <span className="font-medium text-foreground">p.{c.pdfPage}</span> — &ldquo;
                      {c.quote}&rdquo;
                    </>
                  )}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </li>
  );
}

function truncate(s: string, max: number): string {
  if (s.length <= max) return s;
  return `${s.slice(0, max - 1).trimEnd()}…`;
}
