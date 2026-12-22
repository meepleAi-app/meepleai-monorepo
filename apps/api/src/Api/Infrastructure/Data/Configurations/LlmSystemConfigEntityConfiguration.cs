using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SystemConfiguration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.Data.Configurations;

/// <summary>
/// Issue #5498: EF Core configuration for LlmSystemConfig entity.
/// </summary>
public sealed class LlmSystemConfigEntityConfiguration : IEntityTypeConfiguration<LlmSystemConfigEntity>
{
    public void Configure(EntityTypeBuilder<LlmSystemConfigEntity> builder)
    {
        builder.ToTable("LlmSystemConfigs", "SystemConfiguration");

        builder.HasKey(e => e.Id);

        builder.Property(e => e.CircuitBreakerFailureThreshold)
            .IsRequired()
            .HasDefaultValue(5);

        builder.Property(e => e.CircuitBreakerOpenDurationSeconds)
            .IsRequired()
            .HasDefaultValue(30);

        builder.Property(e => e.CircuitBreakerSuccessThreshold)
            .IsRequired()
            .HasDefaultValue(3);

        // #4166: HasSentinel. Con un valore predefinito di colonna EF non scrive una proprietà che vale
        // il default del tipo: un tetto di 0 salvato dall'admin diventava 10 $, una quota a 0 il 30%.
        // Con la sentinella a -1, valore fuori dall'intervallo valido, lo 0 si scrive.
        builder.Property(e => e.DailyBudgetUsd)
            .IsRequired()
            .HasPrecision(18, 6)
            .HasDefaultValue(10.00m)
            .HasSentinel(-1m);

        builder.Property(e => e.MonthlyBudgetUsd)
            .IsRequired()
            .HasPrecision(18, 6)
            .HasDefaultValue(100.00m)
            .HasSentinel(-1m);

        // #4166: valori predefiniti uguali a quelli del dominio, così una riga salvata prima della
        // fetta 3 riceve la politica di default e non zero (che vorrebbe dire background a quota 0).
        builder.Property(e => e.DegradeThresholdPercent)
            .IsRequired()
            .HasDefaultValue(80)
            .HasSentinel(-1);

        builder.Property(e => e.BackgroundQuotaPercent)
            .IsRequired()
            .HasDefaultValue(30)
            .HasSentinel(-1);

        builder.Property(e => e.EvaluationQuotaPercent)
            .IsRequired()
            .HasDefaultValue(20)
            .HasSentinel(-1);

        builder.Property(e => e.CreatedAt)
            .IsRequired()
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        builder.Property(e => e.UpdatedAt)
            .IsRequired(false);

        builder.Property(e => e.UpdatedByUserId)
            .IsRequired(false);

        // #5515: SET NULL — la configurazione resta, senza l'admin che l'ha modificata.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.UpdatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
