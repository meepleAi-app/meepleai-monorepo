// Issue #2248 (epic #2242): Silent failure detector for the PDF→KB flag pipeline.
// Counter is incremented by KbFlagDriftAuditJob when it has to RAISE a catalog game's has_knowledge_base: the game has
// a public PDF with a searchable index (#5280) but the inline VectorDocumentIndexedEvent projection never set the flag.
//
// SLO = 0. Any nonzero increment is a P1: the tactical Block A publish was bypassed
// or a new ingestion path was introduced without raising VectorDocumentIndexedEvent.
//
// #5280: lowering the flag is expected (the last public index of a game deleted, made private, or reindexed) and has
// its own counter, not part of the SLO.
using System.Diagnostics.Metrics;

namespace Api.Observability;

internal static partial class MeepleAiMetrics
{
    /// <summary>
    /// Total number of catalog games the periodic audit found with <c>HasKnowledgeBase=false</c> although one of
    /// their public PDFs has a searchable index (#5280; before, a <c>Ready</c> PDF) — proof that the
    /// VectorDocumentIndexedEvent projection did not run for it.
    /// </summary>
    /// <remarks>
    /// Cardinality: zero tags. Per-game labels were considered but rejected
    /// (catalog can hold tens of thousands of SharedGames; an alert on the
    /// aggregate counter is sufficient — operators inspect the audit job's
    /// structured log for the offending IDs).
    /// </remarks>
    public static readonly Counter<long> PdfIndexedNoKbFlagTotal = Meter.CreateCounter<long>(
        name: "meepleai.pdf.indexed.no.kb.flag.total",
        unit: "rows",
        description:
            "Audit counter: a catalog game with a public, indexed PDF AND SharedGame.HasKnowledgeBase=false. " +
            "SLO=0; any increment indicates the publish-event chain is broken (#2243 / #2244 / #5280).");

    /// <summary>
    /// #5280: catalog games whose flag the periodic audit lowered, because none of their public PDFs has a searchable
    /// index any more. Expected, not part of the SLO: a deletion, a PDF made private or a reindex lowers it.
    /// </summary>
    public static readonly Counter<long> CatalogKbFlagLoweredTotal = Meter.CreateCounter<long>(
        name: "meepleai.catalog.kb.flag.lowered.total",
        unit: "rows",
        description:
            "Catalog games whose HasKnowledgeBase the audit lowered: no public, indexed PDF left (#5280). Expected.");

    /// <summary>
    /// Records <paramref name="rows"/> drifted games raised by KbFlagDriftAuditJob.
    /// </summary>
    public static void RecordPdfIndexedNoKbFlagDrift(int rows = 1)
    {
        PdfIndexedNoKbFlagTotal.Add(rows);
    }

    /// <summary>Records <paramref name="rows"/> catalog games whose KB flag KbFlagDriftAuditJob lowered (#5280).</summary>
    public static void RecordCatalogKbFlagLowered(int rows)
    {
        CatalogKbFlagLoweredTotal.Add(rows);
    }
}
