using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.UserNotifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations.UserNotifications;

/// <summary>
/// #5515: la chiave esterna di <see cref="EmailTemplateEntity"/> verso <c>users</c>. Il resto della mappatura resta negli
/// attributi dell'entità.
/// </summary>
internal sealed class EmailTemplateEntityConfiguration : IEntityTypeConfiguration<EmailTemplateEntity>
{
    public void Configure(EntityTypeBuilder<EmailTemplateEntity> builder)
    {
        // #5515: SET NULL — il modello resta, senza l'admin che l'ha modificato per ultimo.
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.LastModifiedBy)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
