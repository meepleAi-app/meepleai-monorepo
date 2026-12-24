using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Domain.Events;
using Api.BoundedContexts.SharedGameCatalog.Domain.Exceptions;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.SharedKernel.Domain.Entities;

namespace Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;

/// <summary>
/// Aggregate root for the AI-first Mechanic Extractor pipeline (ADR-051). Represents a single
/// AI-generated analysis of a game's rulebook PDF, with a lifecycle state machine, per-claim
/// review, suppression kill-switch (T5), and cost cap governance (T8).
/// </summary>
/// <remarks>
/// Lifecycle state machine:
/// <code>
///   Draft (0) ──SubmitForReview──► InReview (1)
///   InReview (1) ──Approve──────► Published (2)   (requires all claims Approved)
///   InReview (1) ──Reject───────► Rejected (3)
///   Rejected (3) ──SubmitForReview──► InReview (1) (re-submit after edits)
/// </code>
/// Suppression (<see cref="IsSuppressed"/>) is orthogonal to <see cref="Status"/>: a Published
/// analysis may be suppressed without changing status. Global query filter hides suppressed rows
/// from player-facing queries.
/// </remarks>
public sealed class MechanicAnalysis : AggregateRoot<Guid>
{
    private readonly List<MechanicClaim> _claims = new();

    private static readonly Dictionary<MechanicAnalysisStatus, MechanicAnalysisStatus[]> ValidTransitions = new()
    {
        [MechanicAnalysisStatus.Draft] = new[] { MechanicAnalysisStatus.InReview },
        [MechanicAnalysisStatus.InReview] = new[] { MechanicAnalysisStatus.Published, MechanicAnalysisStatus.Rejected },
        [MechanicAnalysisStatus.Rejected] = new[] { MechanicAnalysisStatus.InReview },
        [MechanicAnalysisStatus.PartiallyExtracted] = new[] { MechanicAnalysisStatus.InReview, MechanicAnalysisStatus.Rejected },
        [MechanicAnalysisStatus.Published] = Array.Empty<MechanicAnalysisStatus>()
    };

    /// <summary>
    /// System-initiated rejection reasons, used by <see cref="AutoRejectFromDraft"/>.
    /// Distinguishes automated failures (cost cap, LLM catastrophic) from human-initiated
    /// rejections during review.
    /// </summary>
    /// <remarks>
    /// <see cref="PipelineCrashed"/> is reserved for unexpected exceptions that escape the
    /// pipeline's own error handling (DB error, OOM, network timeout, validation crash, etc.).
    /// LLM-specific failures are surfaced by the pipeline as
    /// <c>MechanicPipelineOutcome.AbortedLlmFailed</c> and mapped to <see cref="LlmGenerationFailed"/>
    /// — they never reach the unexpected-failure path. Issue #597.
    /// </remarks>
    public static class AutoRejectionReasons
    {
        public const string CostCapExceeded = "cost_cap_exceeded";
        public const string LlmGenerationFailed = "llm_generation_failed";
        public const string ValidationFailedBeyondRetry = "validation_failed_beyond_retry";
        public const string PipelineCrashed = "pipeline_crashed";

        /// <summary>
        /// The analysis sat in <see cref="MechanicAnalysisStatus.Draft"/> past the configured age, so the pipeline
        /// that owned it is presumed dead (a restart loses the in-memory background task). Issue #4503.
        /// </summary>
        public const string StaleDraftExpired = "stale_draft_expired";
    }

    // === Core identity / lineage ===

    public Guid SharedGameId { get; private set; }
    public Guid PdfDocumentId { get; private set; }
    public string PromptVersion { get; private set; } = string.Empty;

    // === Lifecycle ===

    public MechanicAnalysisStatus Status { get; private set; }

    /// <summary>
    /// L'admin che ha avviato l'estrazione. <see cref="Create"/> lo chiede sempre; diventa <c>null</c> quando quell'admin
    /// cancella l'account (#5515: la chiave verso users è SET NULL), e l'analisi resta agli altri.
    /// </summary>
    public Guid? CreatedBy { get; private set; }

    public DateTime CreatedAt { get; private set; }

    /// <summary>
    /// L'admin della decisione di revisione. <c>null</c> finché nessuno ha deciso, quando la transizione è stata del
    /// sistema (<see cref="AutoRejectFromDraft"/>, <see cref="MarkAsPartiallyExtracted"/>), e quando il revisore ha
    /// cancellato l'account (#5515, decisione D3).
    /// </summary>
    public Guid? ReviewedBy { get; private set; }
    public DateTime? ReviewedAt { get; private set; }
    public string? RejectionReason { get; private set; }

    /// <summary>
    /// FK to the <see cref="MechanicCard"/> this analysis was published into (#527). Null until an
    /// admin explicitly publishes the (already Published-lifecycle) analysis. Enforces the "at most
    /// one card per analysis" invariant (AD-3) and short-circuits duplicate publish attempts (F2).
    /// </summary>
    public Guid? PublishedCardId { get; private set; }

    // === LLM execution snapshot ===

    public int TotalTokensUsed { get; private set; }
    public decimal EstimatedCostUsd { get; private set; }
    public string ModelUsed { get; private set; } = string.Empty;
    public string Provider { get; private set; } = string.Empty;

    // === T8 cost governance (ADR-051) ===

    public decimal CostCapUsd { get; private set; }
    public DateTime? CostCapOverrideAt { get; private set; }
    public Guid? CostCapOverrideBy { get; private set; }
    public string? CostCapOverrideReason { get; private set; }

    /// <summary>
    /// #5515: l'override del tetto è applicato quando ha un'ora. <see cref="CostCapOverrideBy"/> non lo dice: la sua
    /// chiave verso users è SET NULL, e l'override di un admin che ha cancellato l'account resta, senza autore.
    /// </summary>
    public bool IsCostCapOverridden => CostCapOverrideAt is not null;

    // === T5 takedown kill-switch ===

    public bool IsSuppressed { get; private set; }
    public DateTime? SuppressedAt { get; private set; }
    public Guid? SuppressedBy { get; private set; }
    public string? SuppressionReason { get; private set; }
    public DateTime? SuppressionRequestedAt { get; private set; }
    public SuppressionRequestSource? SuppressionRequestSource { get; private set; }

    // === Children ===

    public IReadOnlyList<MechanicClaim> Claims => _claims.AsReadOnly();

    // === AI comprehension certification (ADR-051 M2) ===

    public CertificationStatus CertificationStatus { get; private set; } = CertificationStatus.NotEvaluated;
    public DateTimeOffset? CertifiedAt { get; private set; }
    public Guid? CertifiedByUserId { get; private set; }
    public string? CertificationOverrideReason { get; private set; }
    public Guid? LastMetricsId { get; private set; }

    /// <summary>
    /// Optimistic concurrency token — PostgreSQL's system <c>xmin</c> column value as seen at
    /// load time. Round-tripped through the aggregate so detached <c>DbContext.Update</c> in the
    /// repository preserves the original token (instead of defaulting to 0 and triggering a
    /// spurious concurrency exception on every save).
    /// </summary>
    public uint XminVersion { get; private set; }

    /// <summary>EF Core constructor / repository reconstitution.</summary>
    private MechanicAnalysis() : base()
    {
    }

    private MechanicAnalysis(
        Guid id,
        Guid sharedGameId,
        Guid pdfDocumentId,
        string promptVersion,
        Guid createdBy,
        DateTime createdAt,
        string modelUsed,
        string provider,
        decimal costCapUsd)
        : base(id)
    {
        SharedGameId = sharedGameId;
        PdfDocumentId = pdfDocumentId;
        PromptVersion = promptVersion;
        Status = MechanicAnalysisStatus.Draft;
        CreatedBy = createdBy;
        CreatedAt = createdAt;
        ModelUsed = modelUsed;
        Provider = provider;
        CostCapUsd = costCapUsd;
        IsSuppressed = false;
        TotalTokensUsed = 0;
        EstimatedCostUsd = 0m;
    }

    /// <summary>
    /// Creates a new analysis in <see cref="MechanicAnalysisStatus.Draft"/> status with the
    /// initial set of claims produced by the AI pipeline. The claims list can be empty if the
    /// caller plans to populate it via subsequent calls (but the state will not be valid until
    /// at least one claim exists).
    /// </summary>
    public static MechanicAnalysis Create(
        Guid sharedGameId,
        Guid pdfDocumentId,
        string promptVersion,
        Guid createdBy,
        DateTime createdAt,
        string modelUsed,
        string provider,
        decimal costCapUsd,
        IEnumerable<MechanicClaim>? initialClaims = null)
    {
        if (sharedGameId == Guid.Empty)
        {
            throw new ArgumentException("SharedGameId cannot be empty.", nameof(sharedGameId));
        }

        if (pdfDocumentId == Guid.Empty)
        {
            throw new ArgumentException("PdfDocumentId cannot be empty.", nameof(pdfDocumentId));
        }

        if (string.IsNullOrWhiteSpace(promptVersion))
        {
            throw new ArgumentException("PromptVersion is required for reproducibility (ADR-051 T7).", nameof(promptVersion));
        }

        if (createdBy == Guid.Empty)
        {
            throw new ArgumentException("CreatedBy cannot be empty.", nameof(createdBy));
        }

        if (string.IsNullOrWhiteSpace(modelUsed))
        {
            throw new ArgumentException("ModelUsed is required.", nameof(modelUsed));
        }

        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new ArgumentException("Provider is required.", nameof(provider));
        }

        if (costCapUsd <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(costCapUsd),
                costCapUsd,
                "CostCapUsd must be strictly positive (ADR-051 T8).");
        }

        var analysis = new MechanicAnalysis(
            id: Guid.NewGuid(),
            sharedGameId: sharedGameId,
            pdfDocumentId: pdfDocumentId,
            promptVersion: promptVersion.Trim(),
            createdBy: createdBy,
            createdAt: createdAt,
            modelUsed: modelUsed.Trim(),
            provider: provider.Trim(),
            costCapUsd: costCapUsd);

        if (initialClaims is not null)
        {
            foreach (var claim in initialClaims)
            {
                analysis._claims.Add(claim);
            }
        }

        return analysis;
    }

    /// <summary>
    /// Rehydrates an aggregate from persistence. Used exclusively by the repository's
    /// <c>MapToDomain</c>; bypasses validation because invariants were already enforced when
    /// the aggregate was originally created. Does NOT raise domain events.
    /// </summary>
    /// <remarks>
    /// Pre-loaded <paramref name="claims"/> are attached as-is; the repository is responsible
    /// for materializing the full graph (Claim + Citations) before calling this factory.
    /// <para>
    /// #5515: <paramref name="createdBy"/> è nullable come la colonna. Un NULL letto in un <see cref="Guid"/> diventerebbe
    /// <see cref="Guid.Empty"/> senza errori, e il salvataggio successivo fallirebbe sulla chiave verso users (23503).
    /// </para>
    /// </remarks>
    public static MechanicAnalysis Reconstitute(
        Guid id,
        Guid sharedGameId,
        Guid pdfDocumentId,
        string promptVersion,
        MechanicAnalysisStatus status,
        Guid? createdBy,
        DateTime createdAt,
        Guid? reviewedBy,
        DateTime? reviewedAt,
        string? rejectionReason,
        int totalTokensUsed,
        decimal estimatedCostUsd,
        string modelUsed,
        string provider,
        decimal costCapUsd,
        DateTime? costCapOverrideAt,
        Guid? costCapOverrideBy,
        string? costCapOverrideReason,
        bool isSuppressed,
        DateTime? suppressedAt,
        Guid? suppressedBy,
        string? suppressionReason,
        DateTime? suppressionRequestedAt,
        SuppressionRequestSource? suppressionRequestSource,
        IEnumerable<MechanicClaim> claims,
        CertificationStatus certificationStatus = CertificationStatus.NotEvaluated,
        DateTimeOffset? certifiedAt = null,
        Guid? certifiedByUserId = null,
        string? certificationOverrideReason = null,
        Guid? lastMetricsId = null,
        uint xminVersion = 0,
        Guid? publishedCardId = null)
    {
        ArgumentNullException.ThrowIfNull(claims);

        var analysis = new MechanicAnalysis
        {
            XminVersion = xminVersion,
            // Base Entity<Guid>.Id has a protected setter, accessible from this derived type.
            Id = id,
            SharedGameId = sharedGameId,
            PdfDocumentId = pdfDocumentId,
            PromptVersion = promptVersion,
            Status = status,
            CreatedBy = createdBy,
            CreatedAt = createdAt,
            ReviewedBy = reviewedBy,
            ReviewedAt = reviewedAt,
            RejectionReason = rejectionReason,
            PublishedCardId = publishedCardId,
            TotalTokensUsed = totalTokensUsed,
            EstimatedCostUsd = estimatedCostUsd,
            ModelUsed = modelUsed,
            Provider = provider,
            CostCapUsd = costCapUsd,
            CostCapOverrideAt = costCapOverrideAt,
            CostCapOverrideBy = costCapOverrideBy,
            CostCapOverrideReason = costCapOverrideReason,
            IsSuppressed = isSuppressed,
            SuppressedAt = suppressedAt,
            SuppressedBy = suppressedBy,
            SuppressionReason = suppressionReason,
            SuppressionRequestedAt = suppressionRequestedAt,
            SuppressionRequestSource = suppressionRequestSource,
            CertificationStatus = certificationStatus,
            CertifiedAt = certifiedAt,
            CertifiedByUserId = certifiedByUserId,
            CertificationOverrideReason = certificationOverrideReason,
            LastMetricsId = lastMetricsId
        };

        foreach (var claim in claims)
        {
            analysis._claims.Add(claim);
        }

        return analysis;
    }

    /// <summary>
    /// Adds a claim to a Draft analysis. Useful for incremental generation (one section at a time).
    /// </summary>
    public void AddClaim(MechanicClaim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);

        if (Status != MechanicAnalysisStatus.Draft)
        {
            throw new InvalidMechanicAnalysisStateException(
                Id,
                Status,
                "add claim",
                MechanicAnalysisStatus.Draft);
        }

        if (claim.AnalysisId != Id)
        {
            throw new ArgumentException(
                $"Claim's AnalysisId ({claim.AnalysisId}) does not match this analysis ({Id}).",
                nameof(claim));
        }

        _claims.Add(claim);
    }

    /// <summary>
    /// Records the LLM usage snapshot (tokens + actual cost) after generation completes.
    /// Callable only in Draft — once submitted for review the snapshot is frozen.
    /// </summary>
    public void RecordUsage(int totalTokensUsed, decimal estimatedCostUsd)
    {
        if (Status != MechanicAnalysisStatus.Draft)
        {
            throw new InvalidMechanicAnalysisStateException(
                Id,
                Status,
                "record LLM usage",
                MechanicAnalysisStatus.Draft);
        }

        if (totalTokensUsed < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalTokensUsed), totalTokensUsed, "Must be non-negative.");
        }

        if (estimatedCostUsd < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(estimatedCostUsd), estimatedCostUsd, "Must be non-negative.");
        }

        TotalTokensUsed = totalTokensUsed;
        EstimatedCostUsd = estimatedCostUsd;
    }

    // === State transitions ===

    /// <summary>
    /// Submits the analysis for admin review. Allowed from Draft (first submit) or Rejected
    /// (resubmit after edits).
    /// </summary>
    /// <param name="actorId">L'admin che manda in revisione. <c>null</c> è il sistema: la pipeline che passa la sua bozza
    /// in revisione (#5515, decisione D3). Non è mai <see cref="Guid.Empty"/>.</param>
    /// <param name="utcNow">L'ora della transizione.</param>
    public void SubmitForReview(Guid? actorId, DateTime utcNow)
    {
        if (actorId == Guid.Empty)
        {
            throw new ArgumentException("ActorId cannot be empty.", nameof(actorId));
        }

        EnsureTransitionAllowed("submit for review", MechanicAnalysisStatus.InReview);

        if (_claims.Count == 0)
        {
            throw new InvalidOperationException(
                $"Cannot submit MechanicAnalysis {Id} for review: no claims have been added.");
        }

        // Resubmission after rejection: reset claim statuses to Pending so the admin re-reviews them.
        if (Status == MechanicAnalysisStatus.Rejected)
        {
            foreach (var claim in _claims)
            {
                claim.ResetToPending();
            }

            RejectionReason = null;
        }

        // Promotion from a system-initiated partial-extraction checkpoint: claims are already Pending
        // (they were never reviewed), so we only clear the abort marker. The admin is now taking
        // ownership of the salvaged claims and putting them through the normal review flow.
        if (Status == MechanicAnalysisStatus.PartiallyExtracted)
        {
            RejectionReason = null;
        }

        var previous = Status;
        Status = MechanicAnalysisStatus.InReview;
        ReviewedBy = null;
        ReviewedAt = null;

        AddDomainEvent(new MechanicAnalysisStatusChangedEvent(Id, previous, Status, actorId, note: null));
    }

    /// <summary>
    /// Approves the analysis and transitions it to Published. Requires every claim to be Approved.
    /// </summary>
    /// <remarks>
    /// <see cref="MechanicAnalysisStatus.Published"/> means the analysis <em>lifecycle</em> is frozen
    /// and eligible for publication into a user-facing <see cref="MechanicCard"/>. It does NOT create
    /// the card — publishing the card surface is a separate, explicit admin act (AD-2, #527), tracked
    /// by <see cref="PublishedCardId"/>. Approving multiple analyses does not publish any of them.
    /// <para>
    /// Every claim's structure must also satisfy the override-graph invariants (spec 2026-10-08 §2):
    /// the published card is the contract of the rule validator, and claims built by the parser never
    /// went through <see cref="SetClaimStructure"/>.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidMechanicAnalysisStateException">The status does not allow the transition, or a
    /// claim's structure violates an invariant (the message names the first offending claim).</exception>
    public void Approve(Guid reviewerId, DateTime utcNow)
    {
        if (reviewerId == Guid.Empty)
        {
            throw new ArgumentException("ReviewerId cannot be empty.", nameof(reviewerId));
        }

        EnsureTransitionAllowed("approve", MechanicAnalysisStatus.Published);

        if (_claims.Count == 0)
        {
            throw new InvalidOperationException(
                $"Cannot approve MechanicAnalysis {Id}: it has no claims.");
        }

        if (_claims.Any(c => c.Status != MechanicClaimStatus.Approved))
        {
            throw new InvalidOperationException(
                $"Cannot approve MechanicAnalysis {Id}: not all claims are Approved " +
                $"(Pending={_claims.Count(c => c.Status == MechanicClaimStatus.Pending)}, " +
                $"Rejected={_claims.Count(c => c.Status == MechanicClaimStatus.Rejected)}).");
        }

        foreach (var claim in _claims)
        {
            if (FindStructureViolation(claim.Id, CurrentStructureOf(claim)) is { } violation)
            {
                throw InvalidMechanicAnalysisStateException.ForInvalidClaimStructure(
                    Id, Status, "approve", claim.Id, violation);
            }
        }

        var previous = Status;
        Status = MechanicAnalysisStatus.Published;
        ReviewedBy = reviewerId;
        ReviewedAt = utcNow;

        AddDomainEvent(new MechanicAnalysisStatusChangedEvent(Id, previous, Status, reviewerId, note: null));
    }

    /// <summary>
    /// Links this analysis to the <see cref="MechanicCard"/> it was published into (#527). Sets the
    /// <see cref="PublishedCardId"/> FK, enforcing the "publish once" invariant. Must be called by the
    /// publish handler in the same transaction that inserts the card.
    /// </summary>
    /// <exception cref="InvalidMechanicAnalysisStateException">Thrown if the analysis is not Published.</exception>
    /// <exception cref="InvalidOperationException">Thrown if the analysis already has a published card (F2).</exception>
    public void MarkPublished(Guid cardId)
    {
        if (cardId == Guid.Empty)
        {
            throw new ArgumentException("CardId cannot be empty.", nameof(cardId));
        }

        if (Status != MechanicAnalysisStatus.Published)
        {
            throw new InvalidMechanicAnalysisStateException(
                Id,
                Status,
                "mark published card",
                MechanicAnalysisStatus.Published);
        }

        if (PublishedCardId is not null)
        {
            throw new InvalidOperationException(
                $"MechanicAnalysis {Id} is already published as card {PublishedCardId}.");
        }

        PublishedCardId = cardId;
    }

    /// <summary>
    /// Rejects the analysis with a reason. The analysis can later be resubmitted via
    /// <see cref="SubmitForReview(Guid?, DateTime)"/> after the author edits the claims.
    /// </summary>
    public void Reject(Guid reviewerId, string reason, DateTime utcNow)
    {
        if (reviewerId == Guid.Empty)
        {
            throw new ArgumentException("ReviewerId cannot be empty.", nameof(reviewerId));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Rejection reason is required.", nameof(reason));
        }

        EnsureTransitionAllowed("reject", MechanicAnalysisStatus.Rejected);

        var previous = Status;
        Status = MechanicAnalysisStatus.Rejected;
        ReviewedBy = reviewerId;
        ReviewedAt = utcNow;
        RejectionReason = reason.Trim();

        AddDomainEvent(new MechanicAnalysisStatusChangedEvent(Id, previous, Status, reviewerId, RejectionReason));
    }

    /// <summary>
    /// System-initiated rejection from <see cref="MechanicAnalysisStatus.Draft"/>, bypassing the
    /// normal <c>Draft → InReview → Rejected</c> flow. Used by the generation pipeline (M1.2) when
    /// the run aborts mid-generation (cost cap exceeded, catastrophic LLM failure, validation beyond
    /// retry budget). Preserves any partial claims generated so far as evidence.
    /// </summary>
    /// <param name="reason">One of <see cref="AutoRejectionReasons"/> constants; free-form strings
    /// are accepted for forward-compatibility but discouraged.</param>
    /// <param name="actorId">L'attore registrato come revisore e sull'evento. Le transizioni automatiche passano
    /// <c>null</c>, cioè il sistema (#5515, decisione D3): prima copiavano <see cref="CreatedBy"/>. Non è mai
    /// <see cref="Guid.Empty"/>.</param>
    /// <param name="utcNow">Timestamp for the rejection event.</param>
    /// <exception cref="InvalidMechanicAnalysisStateException">
    /// Thrown if the aggregate is not currently in <see cref="MechanicAnalysisStatus.Draft"/>.
    /// </exception>
    public void AutoRejectFromDraft(string reason, Guid? actorId, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Auto-rejection reason is required.", nameof(reason));
        }

        if (actorId == Guid.Empty)
        {
            throw new ArgumentException("ActorId cannot be empty.", nameof(actorId));
        }

        if (Status != MechanicAnalysisStatus.Draft)
        {
            throw new InvalidMechanicAnalysisStateException(
                Id,
                Status,
                "auto-reject from draft",
                MechanicAnalysisStatus.Draft);
        }

        var previous = Status;
        Status = MechanicAnalysisStatus.Rejected;
        ReviewedBy = actorId;
        ReviewedAt = utcNow;
        RejectionReason = reason.Trim();

        AddDomainEvent(new MechanicAnalysisStatusChangedEvent(Id, previous, Status, actorId, RejectionReason));
    }

    /// <summary>
    /// System-initiated checkpoint from <see cref="MechanicAnalysisStatus.Draft"/> when the M1.2
    /// generation pipeline aborts mid-run but at least one section was successfully parsed before
    /// the abort. Distinct from <see cref="AutoRejectFromDraft"/>: surviving claims are preserved
    /// so admins can triage what was extracted instead of having to re-run the whole pipeline.
    /// Added in ADR-051 Sprint 2 — relaxes the executor's original all-or-nothing atomicity invariant.
    /// </summary>
    /// <param name="reason">One of <see cref="AutoRejectionReasons"/> constants; the same vocabulary
    /// as <see cref="AutoRejectFromDraft"/> is reused since the failure modes are identical.</param>
    /// <param name="actorId">L'attore registrato come revisore e sull'evento. La pipeline passa <c>null</c>, cioè il
    /// sistema (#5515, decisione D3): prima copiava <see cref="CreatedBy"/>. Non è mai <see cref="Guid.Empty"/>.</param>
    /// <param name="utcNow">Timestamp for the checkpoint event.</param>
    /// <exception cref="InvalidMechanicAnalysisStateException">
    /// Thrown if the aggregate is not currently in <see cref="MechanicAnalysisStatus.Draft"/>.
    /// </exception>
    public void MarkAsPartiallyExtracted(string reason, Guid? actorId, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Partial-extraction reason is required.", nameof(reason));
        }

        if (actorId == Guid.Empty)
        {
            throw new ArgumentException("ActorId cannot be empty.", nameof(actorId));
        }

        if (Status != MechanicAnalysisStatus.Draft)
        {
            throw new InvalidMechanicAnalysisStateException(
                Id,
                Status,
                "mark as partially extracted",
                MechanicAnalysisStatus.Draft);
        }

        var previous = Status;
        Status = MechanicAnalysisStatus.PartiallyExtracted;
        ReviewedBy = actorId;
        ReviewedAt = utcNow;
        RejectionReason = reason.Trim();

        AddDomainEvent(new MechanicAnalysisStatusChangedEvent(Id, previous, Status, actorId, RejectionReason));
    }

    /// <summary>
    /// Approves a single claim, optionally capturing a review note (#526 AC-6) and optionally applying a
    /// reviewer-supplied structure in the same step. Valid only while the analysis is InReview.
    /// </summary>
    /// <remarks>
    /// The structure that will be in effect after the call — <paramref name="structure"/> when supplied,
    /// otherwise the claim's current one — must satisfy the override-graph invariants (spec 2026-10-08 §2):
    /// claims built by the parser never went through <see cref="SetClaimStructure"/>, so this is where their
    /// structure is checked. Validation runs before any mutation, so a violation leaves the claim untouched.
    /// Supplying the structure here (rather than calling <see cref="SetClaimStructure"/> afterwards) lets a
    /// Rejected claim be approved and corrected in one call, and lets a reviewer fix an invalid proposal.
    /// </remarks>
    /// <exception cref="ArgumentException">The resulting structure violates an invariant.</exception>
    public void ApproveClaim(
        Guid claimId,
        Guid reviewerId,
        DateTime utcNow,
        string? note = null,
        MechanicClaimStructure? structure = null)
    {
        var claim = RequireClaimUnderReview(claimId, "approve claim");
        ValidateStructureInGraph(claimId, structure ?? CurrentStructureOf(claim));
        claim.Approve(reviewerId, utcNow, note);
        if (structure is not null)
        {
            claim.ApplyStructure(Detached(structure));
        }
    }

    /// <summary>
    /// True when the claim's CURRENT structure satisfies the override-graph invariants (spec 2026-10-08 §2).
    /// Lets the bulk approve skip invalid claims instead of failing the whole batch.
    /// </summary>
    public bool HasValidClaimStructure(Guid claimId)
    {
        var claim = _claims.FirstOrDefault(c => c.Id == claimId)
            ?? throw new InvalidOperationException($"Claim {claimId} does not belong to analysis {Id}.");
        return FindStructureViolation(claimId, CurrentStructureOf(claim)) is null;
    }

    /// <summary>
    /// Rejects a single claim with a note. Valid only while the analysis is InReview.
    /// </summary>
    public void RejectClaim(Guid claimId, Guid reviewerId, string note, DateTime utcNow)
    {
        var claim = RequireClaimUnderReview(claimId, "reject claim");
        claim.Reject(reviewerId, note, utcNow);
    }

    /// <summary>
    /// Sets Kind/Priority/Overrides/Trigger on one claim (spec 2026-10-08 §2). Allowed while the claim
    /// is Pending or Approved (the card changes only at the next publish). Validates the override
    /// graph of the whole analysis: same-analysis targets, no self/Example edges, acyclic.
    /// </summary>
    public void SetClaimStructure(Guid claimId, MechanicClaimStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);
        var claim = _claims.FirstOrDefault(c => c.Id == claimId)
            ?? throw new InvalidOperationException($"Claim {claimId} does not belong to analysis {Id}.");

        if (claim.Status == MechanicClaimStatus.Rejected)
        {
            throw new InvalidOperationException($"Claim {claimId} is Rejected; structure cannot be changed.");
        }

        ValidateStructureInGraph(claimId, structure);
        claim.ApplyStructure(Detached(structure));
    }

    private static MechanicClaimStructure CurrentStructureOf(MechanicClaim claim) =>
        new(claim.Kind, claim.Priority, claim.Overrides, claim.Trigger);

    // De-duplicated COPY of the overrides: ApplyStructure clears the claim's list before adding, so a
    // structure built on a claim's own Overrides view must not be read after the clear.
    private static MechanicClaimStructure Detached(MechanicClaimStructure structure) =>
        structure with { Overrides = structure.Overrides.Distinct().ToList() };

    /// <summary>
    /// Throws when <paramref name="structure"/>, applied to <paramref name="claimId"/>, would violate an
    /// override-graph invariant (spec 2026-10-08 §2). Shared by <see cref="SetClaimStructure"/>,
    /// <see cref="ApproveClaim"/> and, through <see cref="FindStructureViolation"/>, by <see cref="Approve"/>
    /// and <see cref="HasValidClaimStructure"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The structure violates an invariant (parameter name <c>structure</c>).</exception>
    private void ValidateStructureInGraph(Guid claimId, MechanicClaimStructure structure)
    {
        if (FindStructureViolation(claimId, structure) is { } violation)
        {
            throw new ArgumentException(violation, nameof(structure));
        }
    }

    /// <summary>
    /// Returns the first invariant <paramref name="structure"/> would violate on <paramref name="claimId"/> —
    /// self override, target outside the analysis, Example in an edge (either end), unbound Exception, cycle on
    /// the graph as it WOULD be after the change — or <c>null</c> when it is valid.
    /// </summary>
    private string? FindStructureViolation(Guid claimId, MechanicClaimStructure structure)
    {
        var overrides = structure.Overrides.Distinct().ToList();
        if (overrides.Contains(claimId))
        {
            return "A claim cannot override itself.";
        }

        foreach (var target in overrides)
        {
            var t = _claims.FirstOrDefault(c => c.Id == target);
            if (t is null)
            {
                return $"Override target {target} is not a claim of the same analysis.";
            }

            if (t.Kind == MechanicClaimKind.Example)
            {
                return "An Example claim cannot be overridden.";
            }
        }

        if (structure.Kind == MechanicClaimKind.Example)
        {
            if (overrides.Count > 0)
            {
                return "An Example claim cannot override other claims.";
            }

            if (_claims.Any(c => c.Id != claimId && c.Overrides.Contains(claimId)))
            {
                return "An Example claim cannot be the target of an override.";
            }
        }

        if (structure.Kind == MechanicClaimKind.Exception && overrides.Count == 0 && structure.Trigger is null)
        {
            return "An Exception claim needs at least one Overrides target or a Trigger.";
        }

        var edges = _claims.ToDictionary(c => c.Id, c => c.Id == claimId ? (IReadOnlyList<Guid>)overrides : c.Overrides);
        return HasCycle(edges) ? "Overrides would create a cycle." : null;
    }

    private static bool HasCycle(IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> edges)
    {
        var visiting = new HashSet<Guid>();
        var done = new HashSet<Guid>();
        bool Visit(Guid n)
        {
            if (done.Contains(n))
            {
                return false;
            }
            if (!visiting.Add(n))
            {
                return true;
            }
            if (edges.TryGetValue(n, out var next))
            {
                foreach (var m in next)
                {
                    if (Visit(m)) { return true; }
                }
            }
            visiting.Remove(n);
            done.Add(n);
            return false;
        }
        return edges.Keys.Any(Visit);
    }

    // === Suppression (T5 kill-switch) ===

    /// <summary>
    /// Applies a takedown (suppress) on the analysis. Allowed from any status — suppression is
    /// orthogonal to lifecycle.
    /// </summary>
    public void Suppress(
        Guid actorId,
        string reason,
        SuppressionRequestSource requestSource,
        DateTime? requestedAt,
        DateTime utcNow)
    {
        if (actorId == Guid.Empty)
        {
            throw new ArgumentException("ActorId cannot be empty.", nameof(actorId));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Suppression reason is required (legal evidence chain).", nameof(reason));
        }

        if (IsSuppressed)
        {
            throw new InvalidOperationException($"MechanicAnalysis {Id} is already suppressed.");
        }

        IsSuppressed = true;
        SuppressedAt = utcNow;
        SuppressedBy = actorId;
        SuppressionReason = reason.Trim();
        SuppressionRequestSource = requestSource;
        SuppressionRequestedAt = requestedAt;

        AddDomainEvent(new MechanicAnalysisSuppressedEvent(
            Id,
            actorId,
            SuppressionReason,
            requestSource,
            requestedAt));
    }

    /// <summary>
    /// Lifts the takedown. Clears all suppression tracking fields.
    /// </summary>
    public void Unsuppress(Guid actorId, string reason, DateTime utcNow)
    {
        if (actorId == Guid.Empty)
        {
            throw new ArgumentException("ActorId cannot be empty.", nameof(actorId));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Unsuppression reason is required.", nameof(reason));
        }

        if (!IsSuppressed)
        {
            throw new InvalidOperationException($"MechanicAnalysis {Id} is not suppressed.");
        }

        IsSuppressed = false;
        SuppressedAt = null;
        SuppressedBy = null;
        SuppressionReason = null;
        SuppressionRequestSource = null;
        SuppressionRequestedAt = null;

        AddDomainEvent(new MechanicAnalysisUnsuppressedEvent(Id, actorId, reason.Trim()));
    }

    // === T8 cost cap override ===

    /// <summary>
    /// Raises the cost cap with an admin justification. All three override fields are set
    /// atomically (DB CHECK enforces all-or-none).
    /// </summary>
    public void OverrideCostCap(Guid actorId, decimal newCapUsd, string reason, DateTime utcNow)
    {
        if (actorId == Guid.Empty)
        {
            throw new ArgumentException("ActorId cannot be empty.", nameof(actorId));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Override reason is required.", nameof(reason));
        }

        if (newCapUsd <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(newCapUsd),
                newCapUsd,
                "New cap must be strictly positive.");
        }

        if (newCapUsd <= CostCapUsd)
        {
            throw new ArgumentOutOfRangeException(
                nameof(newCapUsd),
                newCapUsd,
                $"New cap must be greater than the current cap ({CostCapUsd:C}).");
        }

        var previous = CostCapUsd;
        CostCapUsd = newCapUsd;
        CostCapOverrideAt = utcNow;
        CostCapOverrideBy = actorId;
        CostCapOverrideReason = reason.Trim();

        AddDomainEvent(new MechanicAnalysisCostCapOverriddenEvent(
            Id,
            actorId,
            previous,
            newCapUsd,
            CostCapOverrideReason,
            CostCapOverrunCause.AdminOverride));
    }

    /// <summary>
    /// #2494 AC-5 — Records that the pipeline detected cumulative cost exceeding the cap
    /// AFTER at least one section completed. Raises a <see cref="MechanicAnalysisCostCapOverriddenEvent"/>
    /// with <see cref="CostCapOverrunCause.MidStreamOverrun"/> for downstream audit/observability.
    /// Does NOT mutate <see cref="CostCapUsd"/> — the cap was breached, not raised.
    /// </summary>
    /// <param name="cumulativeCostUsd">
    /// Pipeline-observed cumulative cost at the moment of detection. Must be &gt; <see cref="CostCapUsd"/>.
    /// </param>
    /// <param name="actorId">
    /// Actor recorded on the event. La pipeline passa <c>null</c>, cioè il sistema (#5515, decisione D3): prima passava
    /// <see cref="CreatedBy"/>. Non è mai <see cref="Guid.Empty"/>.
    /// </param>
    /// <remarks>
    /// State transition to <see cref="MechanicAnalysisStatus.PartiallyExtracted"/> is handled
    /// separately by <c>SubmitForReview</c>/auto-rejection paths in the executor; this method
    /// only records the cost-cap breach event.
    /// </remarks>
    public void RecordMidStreamCostCapOverrun(decimal cumulativeCostUsd, Guid? actorId)
    {
        if (actorId == Guid.Empty)
        {
            throw new ArgumentException("ActorId cannot be empty.", nameof(actorId));
        }

        // Aggregate invariant: mid-stream overrun is a Draft-only signal. Once the
        // aggregate transitions out of Draft (PartiallyExtracted / Rejected / Published)
        // the cost-cap state is sealed and recording a second event would confuse
        // downstream audit consumers.
        if (Status != MechanicAnalysisStatus.Draft)
        {
            throw new InvalidMechanicAnalysisStateException(
                Id, Status, "record mid-stream cost cap overrun", MechanicAnalysisStatus.Draft);
        }

        if (cumulativeCostUsd <= CostCapUsd)
        {
            throw new ArgumentOutOfRangeException(
                nameof(cumulativeCostUsd),
                cumulativeCostUsd,
                $"Mid-stream overrun requires cumulative cost ({cumulativeCostUsd:C}) " +
                $"strictly greater than current cap ({CostCapUsd:C}).");
        }

        AddDomainEvent(new MechanicAnalysisCostCapOverriddenEvent(
            Id,
            actorId,
            previousCapUsd: CostCapUsd,
            newCapUsd: CostCapUsd, // cap is NOT raised on this path — it was breached
            reason: $"Mid-stream overrun: cumulative {cumulativeCostUsd:F6} USD > cap {CostCapUsd:F6} USD.",
            overrunCause: CostCapOverrunCause.MidStreamOverrun,
            observedCumulativeCostUsd: cumulativeCostUsd));
    }

    // === AI comprehension certification methods (ADR-051 M2) ===

    /// <summary>
    /// Syncs certification state from a freshly computed <see cref="MechanicAnalysisMetrics"/>
    /// snapshot. Should be called by the application layer after each metrics computation run.
    /// </summary>
    public void ApplyMetricsResult(MechanicAnalysisMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        if (metrics.MechanicAnalysisId != Id) throw new ArgumentException("Metrics do not belong to this analysis.", nameof(metrics));
        LastMetricsId = metrics.Id;
        CertificationStatus = metrics.CertificationStatus;
        CertifiedAt = metrics.CertificationStatus == CertificationStatus.Certified ? metrics.ComputedAt : null;
        CertifiedByUserId = null;
        CertificationOverrideReason = null;
    }

    /// <summary>
    /// Raises <see cref="MechanicAnalysisCertifiedEvent"/> for the automatic (non-override)
    /// certification path (ADR-051 M2). Must be called only after <see cref="ApplyMetricsResult"/>
    /// has synced <see cref="CertificationStatus"/> to <see cref="CertificationStatus.Certified"/>
    /// from a metrics computation that passed the configured thresholds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This overload exists because <see cref="AggregateRoot{TId}.AddDomainEvent"/> is
    /// <c>protected</c>: the application handler cannot raise the event directly, so the
    /// aggregate exposes a narrow method that encodes the automatic path's invariants
    /// (<c>WasOverride=false</c>, no override reason, no human actor) and delegates the
    /// event dispatch to the aggregate.
    /// </para>
    /// <para>
    /// <see cref="CertifiedByUserId"/> is <c>null</c> for the automatic path — there is no human actor, and NULL is the
    /// system (#5515: prima era <see cref="Guid.Empty"/>). The override path (<see cref="CertifyViaOverride"/>) carries a
    /// real user id.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the aggregate is not currently <see cref="CertificationStatus.Certified"/> —
    /// the caller must apply metrics first and only invoke this method when the metrics produced
    /// a passing score.
    /// </exception>
    public void RaiseAutomaticCertificationEvent(DateTimeOffset certifiedAt)
    {
        if (CertificationStatus != CertificationStatus.Certified)
        {
            throw new InvalidOperationException(
                $"Cannot raise automatic certification event on MechanicAnalysis {Id}: " +
                $"current CertificationStatus is {CertificationStatus}, expected Certified.");
        }

        AddDomainEvent(new MechanicAnalysisCertifiedEvent(
            AnalysisId: Id,
            SharedGameId: SharedGameId,
            WasOverride: false,
            OverrideReason: null,
            CertifiedByUserId: null,
            CertifiedAt: certifiedAt));
    }

    /// <summary>
    /// Admin escalation path: certifies the analysis despite failing automated thresholds.
    /// Requires a justification of 20..500 characters and prior metrics to have been applied.
    /// </summary>
    public void CertifyViaOverride(string reason, Guid userId, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length is < 20 or > 500)
            throw new ArgumentException("Reason must be 20..500 chars.", nameof(reason));
        if (LastMetricsId is null)
            throw new InvalidOperationException("Cannot override without prior metrics.");
        if (CertificationStatus == CertificationStatus.Certified)
            throw new InvalidOperationException("Already certified.");

        CertificationStatus = CertificationStatus.Certified;
        CertifiedAt = utcNow;
        CertifiedByUserId = userId;
        CertificationOverrideReason = reason;
    }

    /// <summary>
    /// Raises <see cref="MechanicAnalysisCertifiedEvent"/> for the admin-override certification
    /// path (ADR-051 Sprint 1 / Task 24). Must be called only after <see cref="CertifyViaOverride"/>
    /// has mutated <see cref="CertificationStatus"/> to <see cref="CertificationStatus.Certified"/>
    /// and populated <see cref="CertifiedByUserId"/> + <see cref="CertificationOverrideReason"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Symmetric with <see cref="RaiseAutomaticCertificationEvent"/>: the event is dispatched from
    /// the handler rather than inside <see cref="CertifyViaOverride"/> itself because the caller
    /// owns the <c>IUnitOfWork</c> boundary — state mutation and event raise share the same
    /// <c>SaveChangesAsync</c> commit, so either both happen or neither does.
    /// </para>
    /// <para>
    /// <see cref="AggregateRoot{TId}.AddDomainEvent"/> is <c>protected</c>, so the application
    /// handler cannot raise the event directly; this narrow method encodes the override path's
    /// invariants (<c>WasOverride=true</c>, reason + actor id carried forward) and delegates
    /// dispatch to the aggregate.
    /// </para>
    /// </remarks>
    /// <param name="certifiedAt">Timestamp stamped on the event; the handler passes the same value
    /// it used for <see cref="CertifyViaOverride"/> so the aggregate state and the event agree.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the aggregate is not currently <see cref="CertificationStatus.Certified"/> —
    /// the caller must invoke <see cref="CertifyViaOverride"/> first.
    /// </exception>
    public void RaiseOverrideCertificationEvent(DateTimeOffset certifiedAt)
    {
        if (CertificationStatus != CertificationStatus.Certified)
        {
            throw new InvalidOperationException(
                $"Cannot raise override certification event on MechanicAnalysis {Id}: " +
                $"current CertificationStatus is {CertificationStatus}, expected Certified.");
        }

        if (CertifiedByUserId is null)
        {
            throw new InvalidOperationException(
                $"Cannot raise override certification event on MechanicAnalysis {Id}: " +
                $"CertifiedByUserId is null. Override path requires a real actor id — " +
                $"call CertifyViaOverride(reason, userId, utcNow) first.");
        }

        AddDomainEvent(new MechanicAnalysisCertifiedEvent(
            AnalysisId: Id,
            SharedGameId: SharedGameId,
            WasOverride: true,
            OverrideReason: CertificationOverrideReason,
            CertifiedByUserId: CertifiedByUserId,
            CertifiedAt: certifiedAt));
    }

    // === Helpers ===

    private void EnsureTransitionAllowed(string operation, MechanicAnalysisStatus target)
    {
        if (!ValidTransitions.TryGetValue(Status, out var allowedTargets) ||
            Array.IndexOf(allowedTargets, target) < 0)
        {
            var allowedFrom = ValidTransitions
                .Where(kv => kv.Value.Contains(target))
                .Select(kv => kv.Key)
                .ToArray();

            throw new InvalidMechanicAnalysisStateException(
                Id,
                Status,
                operation,
                allowedFrom);
        }
    }

    private MechanicClaim RequireClaimUnderReview(Guid claimId, string operation)
    {
        if (Status != MechanicAnalysisStatus.InReview)
        {
            throw new InvalidMechanicAnalysisStateException(
                Id,
                Status,
                operation,
                MechanicAnalysisStatus.InReview);
        }

        var claim = _claims.FirstOrDefault(c => c.Id == claimId)
            ?? throw new InvalidOperationException(
                $"Claim {claimId} does not belong to MechanicAnalysis {Id}.");

        return claim;
    }
}
