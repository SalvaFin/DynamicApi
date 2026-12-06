using Dynamic.Fidelity.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dynamic.Fidelity.Infrastructure.Persistence.Configurations;

public class ReferralInvitationConfiguration : IEntityTypeConfiguration<ReferralInvitation>
{
    public void Configure(EntityTypeBuilder<ReferralInvitation> builder)
    {
        builder.ToTable("fidelity_referral_invitations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.RecipientEmail).HasMaxLength(255).IsRequired();
        builder.Property(x => x.NormalizedEmail).HasMaxLength(255).IsRequired();
        builder.Property(x => x.InviterName).HasMaxLength(255).IsRequired();
        builder.Property(x => x.BusinessName).HasMaxLength(255).IsRequired();
        // A recipient can receive this benefit only once per business, across all inviters/templates.
        builder.HasIndex(x => new { x.NegocioId, x.NormalizedEmail }).IsUnique();
        builder.HasIndex(x => x.RecipientTicketId).IsUnique();
        builder.HasIndex(x => x.RewardTicketId).IsUnique();
        builder.HasIndex(x => new { x.NormalizedEmail, x.ClaimedAtUtc });
        builder.HasIndex(x => new { x.InviterUserId, x.CreatedAtUtc });
        builder.HasIndex(x => new { x.EmailSentAtUtc, x.NextEmailAttemptAtUtc });
    }
}
