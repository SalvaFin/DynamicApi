using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Dynamic.Promotions.Domain.Entities;

[Table("advertising_templates")]
[Index(nameof(NegocioId), nameof(Name))]
public class AdvertisingTemplate
{
    public Guid Id { get; set; }
    public Guid NegocioId { get; set; }
    [MaxLength(100)] public string Name { get; set; } = "";
    [MaxLength(160)] public string Subject { get; set; } = "";
    public string DesignJson { get; set; } = "";
    public Guid? TicketId { get; set; }
    [ConcurrencyCheck] public Guid Revision { get; set; }
}

[Table("advertising_campaigns")]
[Index(nameof(NegocioId), nameof(CreatedAtUtc))]
public class AdvertisingCampaign
{
    public string? FiltersJson { get; set; }
    public Guid Id { get; set; }
    public Guid NegocioId { get; set; }
    public Guid CreatedBy { get; set; }
    public Guid TemplateId { get; set; }
    public Guid Revision { get; set; }
    [MaxLength(160)] public string Subject { get; set; } = "";
    public string DesignJson { get; set; } = "";
    public string? TicketJson { get; set; }
    public string BusinessName { get; set; } = "";
    public bool Platform { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public ICollection<AdvertisingDelivery> Deliveries { get; set; } = [];
}

[Table("advertising_deliveries")]
[Index(nameof(CampaignId), nameof(UserId), IsUnique = true)]
[Index(nameof(Status), nameof(NextAttemptUtc))]
[Index(nameof(UnsubscribeToken), IsUnique = true)]
public class AdvertisingDelivery
{
    public Guid Id { get; set; }
    public Guid CampaignId { get; set; }
    public AdvertisingCampaign Campaign { get; set; } = null!;
    public Guid UserId { get; set; }
    [MaxLength(256)] public string Email { get; set; } = "";
    public Guid UnsubscribeToken { get; set; }
    [MaxLength(16)] public string Status { get; set; } = "Pending";
    public DateTime NextAttemptUtc { get; set; }
    public int Attempts { get; set; }
    public DateTime? ClaimedUtc { get; set; }
}

[Table("advertising_permissions")]
public class AdvertisingPermission
{
    [Key] public Guid NegocioId { get; set; }
}

[Table("advertising_platform_optins")]
public class AdvertisingPlatformOptIn
{
    [Key] public Guid UserId { get; set; }
    public DateTime AcceptedUtc { get; set; }
}

[Table("advertising_unsubscribes")]
[PrimaryKey(nameof(NegocioId), nameof(UserId))]
public class AdvertisingUnsubscribe
{
    public Guid NegocioId { get; set; }
    public Guid UserId { get; set; }
}
