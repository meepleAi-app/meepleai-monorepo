using Api.BoundedContexts.Administration.Domain.Entities;
using Api.Infrastructure.Entities.Administration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations.Administration;

/// <summary>
/// Entity configuration for <see cref="ContactMessageEntity"/> (#5266).
/// </summary>
internal class ContactMessageEntityConfiguration : IEntityTypeConfiguration<ContactMessageEntity>
{
    public void Configure(EntityTypeBuilder<ContactMessageEntity> builder)
    {
        builder.ToTable("contact_messages");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");

        builder.Property(e => e.Name)
            .HasColumnName("name")
            .IsRequired()
            .HasMaxLength(ContactMessage.NameMaxLength);

        builder.Property(e => e.Email)
            .HasColumnName("email")
            .IsRequired()
            .HasMaxLength(ContactMessage.EmailMaxLength);

        builder.Property(e => e.Subject)
            .HasColumnName("subject")
            .IsRequired()
            .HasMaxLength(32);

        builder.Property(e => e.Message)
            .HasColumnName("message")
            .IsRequired()
            .HasMaxLength(ContactMessage.MessageMaxLength);

        builder.Property(e => e.ReceivedAt)
            .HasColumnName("received_at")
            .IsRequired();

        // The admin list orders by it, and the retention job deletes by it.
        builder.HasIndex(e => e.ReceivedAt);
    }
}
