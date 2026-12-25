using Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Api.Infrastructure.EntityConfigurations;

internal class UserEntityConfiguration : IEntityTypeConfiguration<UserEntity>
{
    public void Configure(EntityTypeBuilder<UserEntity> builder)
    {
        builder.ToTable("users");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasMaxLength(64);
        builder.Property(e => e.Email).IsRequired().HasMaxLength(256);
        // #5160: never NULL in the database. A row inserted without a name gets a generated one there (EF leaves a null
        // string out of the INSERT when the column has a default), the same shape GeneratedDisplayName makes; the
        // migration UsersDisplayNameNotNullWithGeneratedDefault sets the column NOT NULL. Not IsRequired() here: the
        // InMemory provider would then refuse every test entity built without a name, since it knows no SQL default.
        builder.Property(e => e.DisplayName)
            .HasMaxLength(128)
            .HasDefaultValueSql(Api.BoundedContexts.Authentication.Domain.Constants.GeneratedDisplayName.SqlExpression);
        builder.Property(e => e.PasswordHash).IsRequired(false); // Nullable for OAuth-only users
        builder.Property(e => e.Role)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();
        builder.Property(e => e.CreatedAt).IsRequired();

        // User Preferences
        builder.Property(e => e.Language).IsRequired().HasMaxLength(10).HasDefaultValue("en");
        builder.Property(e => e.EmailNotifications).IsRequired().HasDefaultValue(true);
        builder.Property(e => e.Theme).IsRequired().HasMaxLength(20).HasDefaultValue("system");
        builder.Property(e => e.DataRetentionDays).IsRequired().HasDefaultValue(90);
        // #5447: off by default, for the rows that exist too: nobody chose to be found before the setting existed.
        builder.Property(e => e.FindableByName).IsRequired().HasDefaultValue(false);

        // AUTH-07: Two-Factor Authentication
        builder.Property(e => e.TotpSecretEncrypted).HasMaxLength(512);
        builder.Property(e => e.IsTwoFactorEnabled).IsRequired().HasDefaultValue(false);
        builder.Property(e => e.TwoFactorEnabledAt);

        // ISSUE-3071: Email Verification
        builder.Property(e => e.EmailVerified).IsRequired().HasDefaultValue(false);
        builder.Property(e => e.EmailVerifiedAt);

        // ISSUE-3672: Email Verification Grace Period
        builder.Property(e => e.VerificationGracePeriodEndsAt);

        // ISSUE-3141: Gamification (Level/XP)
        builder.Property(e => e.Level).IsRequired().HasDefaultValue(1);
        builder.Property(e => e.ExperiencePoints).IsRequired().HasDefaultValue(0);

        // ISSUE-3339: Account Lockout
        builder.Property(e => e.FailedLoginAttempts).IsRequired().HasDefaultValue(0);
        builder.Property(e => e.LockedUntil);

        // Issue #124: Onboarding interests (JSONB array)
        builder.Property(e => e.Interests)
            .HasColumnType("jsonb")
            .IsRequired(false);

        // Profile & Onboarding
        builder.Property(e => e.AvatarUrl).IsRequired(false).HasMaxLength(2048);
        builder.Property(e => e.Bio).IsRequired(false).HasMaxLength(500);
        builder.Property(e => e.OnboardingWizardSeenAt).IsRequired(false);
        builder.Property(e => e.OnboardingDismissedAt).IsRequired(false);

        // Admin Invitation Flow
        builder.Property(e => e.InvitedByUserId).IsRequired(false);
        builder.Property(e => e.InvitationExpiresAt).IsRequired(false);

        // Relationships
        builder.HasMany(e => e.Sessions)
            .WithOne(s => s.User)
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(e => e.BackupCodes)
            .WithOne(bc => bc.User)
            .HasForeignKey(bc => bc.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // #5515, gruppo E: SET NULL — l'admin che ha invitato. Se cancella l'account, l'invitato resta, e un invito ancora
        // in attesa si attiva lo stesso (User.ActivateFromInvitation accetta un invitante NULL).
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(e => e.InvitedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        // Indexes
        builder.HasIndex(e => e.Email).IsUnique();
    }
}
