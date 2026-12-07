using Api.BoundedContexts.SystemConfiguration.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations.SystemConfiguration;

/// <summary>
/// EF Core configuration for TierDefinition entity.
/// D3: Game Night Flow - tier system definitions.
/// </summary>
internal class TierDefinitionConfiguration : IEntityTypeConfiguration<TierDefinition>
{
    public void Configure(EntityTypeBuilder<TierDefinition> builder)
    {
        builder.ToTable("tier_definitions");
        builder.HasKey(e => e.Id);

        builder.Property(e => e.Name)
            .IsRequired()
            .HasMaxLength(TierDefinition.NameMaxLength)
            .HasColumnName("name");

        builder.Property(e => e.DisplayName)
            .IsRequired()
            .HasMaxLength(TierDefinition.DisplayNameMaxLength)
            .HasColumnName("display_name");

        builder.Property(e => e.LlmModelTier)
            .IsRequired()
            .HasMaxLength(TierDefinition.LlmModelTierMaxLength)
            .HasColumnName("llm_model_tier");

        builder.Property(e => e.IsDefault)
            .HasColumnName("is_default");

        builder.Property(e => e.CreatedAt)
            .IsRequired()
            .HasColumnName("created_at");

        builder.Property(e => e.UpdatedAt)
            .IsRequired()
            .HasColumnName("updated_at");

        // Owned value object — stored as columns in the same table
        builder.OwnsOne(e => e.Limits, limits =>
        {
            limits.Property(l => l.MaxPrivateGames)
                .HasColumnName("max_private_games");
            limits.Property(l => l.MaxPdfUploadsPerMonth)
                .HasColumnName("max_pdf_uploads_per_month");
            limits.Property(l => l.MaxPdfSizeBytes)
                .HasColumnName("max_pdf_size_bytes");
            // Issue #4138 (expand): MaxAgents is retired. The column stays as a shadow property
            // until a later delivery drops it. It is an int NOT NULL: making it nullable (as for
            // the retired string columns) would let new rows hold NULL, and the previous code
            // version — which maps a non-nullable int — would throw reading them after a rollback.
            // Measured: EF writes the shadow int as 0 on INSERT, so NOT NULL holds and the model
            // matches the snapshot — no migration (TierRetiredMaxAgentsColumnsTests).
            limits.Property<int>("MaxAgents")
                .HasColumnName("max_agents");
            limits.Property(l => l.MaxAgentQueriesPerDay)
                .HasColumnName("max_agent_queries_per_day");
            limits.Property(l => l.MaxSessionQueries)
                .HasColumnName("max_session_queries");
            limits.Property(l => l.MaxSessionPlayers)
                .HasColumnName("max_session_players");
            limits.Property(l => l.MaxPhotosPerSession)
                .HasColumnName("max_photos_per_session");
            limits.Property(l => l.SessionSaveEnabled)
                .HasColumnName("session_save_enabled");
            limits.Property(l => l.MaxCatalogProposalsPerWeek)
                .HasColumnName("max_catalog_proposals_per_week");
            // Issue #2750 (C14): monthly gamebook translation quota (display-only).
            limits.Property(l => l.MaxGamebookTranslationsPerMonth)
                .HasColumnName("max_gamebook_translations_per_month");
            // Issue #4212: the library limit, moved into the plan from configuration keys.
            limits.Property(l => l.MaxLibraryGames)
                .HasColumnName("max_library_games");
        });

        // Unique index on name
        builder.HasIndex(e => e.Name).IsUnique();
    }
}
