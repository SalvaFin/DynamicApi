using Dynamic.Notify.Application.Contracts;
using Dynamic.Notify.Application.Options;
using Dynamic.Promotions.Application.Options;
using Dynamic.Promotions.Application.Services;
using Dynamic.Promotions.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dynamic.Promotions.Infrastructure.Workers;

public class AdvertisingDispatch(DynamicPromotionsDbContext db, AdvertisingAudience audience, IEmailNotificationService email,
    IOptions<SmtpOptions> smtp, IOptions<PromotionDispatchOptions> dispatch, IOptions<PromotionEmailOptions> options,
    ILogger<AdvertisingDispatch> logger)
{
    public async Task ProcessBatch(CancellationToken ct)
    {
        if (!smtp.Value.Enabled) return;
        var now = DateTime.UtcNow;
        var ready = db.AdvertisingDeliveries.Where(x =>
            (x.Status == "Pending" || x.Status == "Processing") && x.NextAttemptUtc <= now);
        var ids = await ready.OrderBy(x => x.NextAttemptUtc).Select(x => x.Id).Take(dispatch.Value.EmailBatchSize).ToListAsync(ct);
        foreach (var id in ids)
        {
            int claimed = await ready.Where(x => x.Id == id).ExecuteUpdateAsync(set => set
                .SetProperty(x => x.Status, "Processing").SetProperty(x => x.NextAttemptUtc, DateTime.UtcNow.AddMinutes(10))
                .SetProperty(x => x.Attempts, x => x.Attempts + 1), ct);
            if (claimed == 0) continue;
            var delivery = await db.AdvertisingDeliveries.Include(x => x.Campaign).SingleAsync(x => x.Id == id, ct);
            try
            {
                if (await audience.StillEligible(delivery.Campaign.NegocioId, delivery.Campaign.Platform, delivery.UserId, delivery.Email, ct))
                {
                    await email.SendAsync(AdvertisingEmail.Build(delivery, options.Value), ct);
                    delivery.Status = "Sent";
                }
                else delivery.Status = "Skipped";
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Fallo de publicidad {DeliveryId} en el intento {Attempts} ({ErrorType})", id, delivery.Attempts, e.GetType().Name);
                delivery.Status = delivery.Attempts >= dispatch.Value.MaxEmailAttempts ? "Failed" : "Pending";
                delivery.NextAttemptUtc = DateTime.UtcNow.AddMinutes(Math.Min(60, Math.Pow(2, delivery.Attempts)));
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            await Task.Delay(TimeSpan.FromMinutes(1d / dispatch.Value.EmailsPerMinute), ct);
        }
    }
}
