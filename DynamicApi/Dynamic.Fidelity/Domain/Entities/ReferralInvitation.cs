namespace Dynamic.Fidelity.Domain.Entities;

public class ReferralInvitation
{
    public Guid Id { get; set; }
    public Guid NegocioId { get; set; }
    public Guid InviterUserId { get; set; }
    public string RecipientEmail { get; set; } = string.Empty;
    public string NormalizedEmail { get; set; } = string.Empty;
    public Guid RecipientTicketId { get; set; }
    public Guid? RecipientUserId { get; set; }
    public Guid? RewardTicketId { get; set; }
    public string InviterName { get; set; } = string.Empty;
    public string BusinessName { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ClaimedAtUtc { get; set; }
    public DateTime? RewardedAtUtc { get; set; }
    public DateTime? EmailSentAtUtc { get; set; }
    public DateTime NextEmailAttemptAtUtc { get; set; }
    public int EmailAttempts { get; set; }
}
