using Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations;

// #5449: requests to move an account to another address, waiting for the confirmation link.
internal class EmailChangeRequestEntityConfiguration : IEntityTypeConfiguration<EmailChangeRequestEntity>
{
    public void Configure(EntityTypeBuilder<EmailChangeRequestEntity> builder)
    {
        builder.ToTable("email_change_requests");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.UserId).IsRequired();
        // The domain's Email accepts up to 256 characters.
        builder.Property(e => e.CurrentEmail).IsRequired().HasMaxLength(256);
        builder.Property(e => e.NewEmail).IsRequired().HasMaxLength(256);
        builder.Property(e => e.ConfirmTokenHash).IsRequired().HasMaxLength(128);
        builder.Property(e => e.CancelTokenHash).IsRequired().HasMaxLength(128);
        builder.Property(e => e.CreatedAt).IsRequired();
        builder.Property(e => e.ExpiresAt).IsRequired();
        builder.Property(e => e.ConfirmedAt);
        builder.Property(e => e.CancelledAt);
        builder.Property(e => e.SupersededAt);
        builder.Property(e => e.PreviousEmailVerified);
        builder.Property(e => e.PreviousEmailVerifiedAt);
        builder.Property(e => e.PreviousVerificationGracePeriodEndsAt);
        builder.Property(e => e.RevertedAt);

        // Optimistic concurrency via Postgres xmin (ADR-060): a confirmation and a cancellation of the same request at
        // the same instant cannot both be written. xmin is a system column: EF maps it and creates nothing.
        // EmailChangeRequestRepository.UpdateAsync sets its original value to the one the request was read with.
        builder.Property(e => e.Xmin)
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate()
            .IsConcurrencyToken();

        // The request goes with the account (#5369: an FK to users is Cascade or SetNull).
        builder.HasOne(e => e.User)
            .WithMany()
            .HasForeignKey(e => e.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => e.ConfirmTokenHash).IsUnique();
        builder.HasIndex(e => e.CancelTokenHash).IsUnique();
        builder.HasIndex(e => e.UserId);
    }
}
