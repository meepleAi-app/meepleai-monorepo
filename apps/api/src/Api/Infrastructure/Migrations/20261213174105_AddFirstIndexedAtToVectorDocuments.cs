using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// Issue #5324: <c>vector_documents.first_indexed_at</c>, the first completion of an index, which is what
    /// «new this week» reads. <c>"IndexedAt"</c> is the LAST completion: every reindex, retry, re-embedding and
    /// RAG import writes it again, and a KB months old looked new for a week after any of them.
    /// <para>
    /// <b>Backfill.</b> No column holds the first completion, so the earliest recorded one stands in for it,
    /// on every row that was completed at least once (<c>"IndexedAt"</c> is written only together with
    /// «completed» and never cleared, so a row now «processing» or «failed» after a reindex counts too):
    /// <list type="bullet">
    /// <item><c>"IndexedAt"</c>, the last completion;</item>
    /// <item>the first <c>Completed</c> processing job of the PDF: a reindex queues a new job and leaves the
    /// old ones, but only the queue paths have jobs;</item>
    /// <item>the first <c>kb.doc.indexed</c> event of the PDF in <c>domain_event_logs</c>, raised by the
    /// domain transition to Ready of the inline upload; the queue paths set Ready without it.</item>
    /// </list>
    /// A reindex or a re-embedding moves only the first one, so the earliest of the three keeps an old KB old
    /// wherever a job or an event survives. A row never completed keeps null: its first completion writes it.
    /// </para>
    /// </summary>
    public partial class AddFirstIndexedAtToVectorDocuments : Migration
    {
        /// <summary>The backfill, run by <see cref="Up"/>; exposed so a test runs the same text.</summary>
        internal const string BackfillSql = """
            UPDATE vector_documents AS vd
            SET first_indexed_at = LEAST(
                vd."IndexedAt",
                (SELECT MIN(pj.completed_at)
                 FROM processing_jobs AS pj
                 WHERE pj.pdf_document_id = vd."PdfDocumentId" AND pj.status = 'Completed'),
                (SELECT MIN(el."OccurredAt")
                 FROM domain_event_logs AS el
                 WHERE el."AggregateId" = vd."PdfDocumentId" AND el."EventType" = 'kb.doc.indexed'))
            WHERE vd.first_indexed_at IS NULL
              AND vd."IndexedAt" IS NOT NULL;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "first_indexed_at",
                table: "vector_documents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql(BackfillSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "first_indexed_at",
                table: "vector_documents");
        }
    }
}
