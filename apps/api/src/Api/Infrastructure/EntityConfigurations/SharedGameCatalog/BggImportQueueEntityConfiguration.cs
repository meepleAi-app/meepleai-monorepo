using Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations.SharedGameCatalog;

/// <summary>
/// #5515: la chiave esterna di <see cref="BggImportQueueEntity"/> verso <c>users</c>. Il resto della mappatura resta negli
/// attributi e nelle convenzioni.
/// </summary>
internal sealed class BggImportQueueEntityConfiguration : IEntityTypeConfiguration<BggImportQueueEntity>
{
    public void Configure(EntityTypeBuilder<BggImportQueueEntity> builder)
    {
        // #5515: SET NULL — il job resta in coda e nello storico, senza l'admin che l'ha chiesto.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.RequestedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
