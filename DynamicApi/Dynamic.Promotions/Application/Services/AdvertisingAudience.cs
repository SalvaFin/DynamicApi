using Dynamic.Promotions.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dynamic.Promotions.Application.Services;

public class AdvertisingAudience(DynamicPromotionsDbContext db)
{
    // These modules share the MariaDB database, as in PromotionAudienceBuilder.
    private const string Eligible = """
        FROM users u
        JOIN negocios n ON n.Id = {0} AND NOT n.IsDeleted AND n.Activo AND n.PermiteNotificacionesEmail
        LEFT JOIN negocio_audience_memberships m ON m.NegocioId = n.Id AND m.UserId = u.Id
        LEFT JOIN advertising_platform_optins p ON p.UserId = u.Id
        LEFT JOIN advertising_unsubscribes s ON s.NegocioId = n.Id AND s.UserId = u.Id
        WHERE u.Status = 'Active' AND u.RegistrationCompleted AND u.Role <> 'Admin'
          AND u.Email IS NOT NULL AND TRIM(u.Email) <> ''
          AND s.UserId IS NULL AND (m.Id IS NULL OR m.PermiteCorreosPromocionales)
          AND ({1} = 0 OR EXISTS (SELECT 1 FROM advertising_permissions a WHERE a.NegocioId = n.Id))
          AND ((m.Activa AND m.FechaBajaUtc IS NULL) OR ({1} = 1 AND p.UserId IS NOT NULL))
        """;

    private const string FilterSql = """
          AND ({4} IS NULL OR u.Gender = {4})
          AND ({5} IS NULL OR TIMESTAMPDIFF(YEAR, u.BirthDate, UTC_DATE()) >= {5})
          AND ({6} IS NULL OR TIMESTAMPDIFF(YEAR, u.BirthDate, UTC_DATE()) <= {6})
          AND (JSON_LENGTH({7}) = 0 OR JSON_CONTAINS({7}, JSON_QUOTE(u.Province)))
        """;

    private static object[] Parameters(Guid business, bool platform, Guid campaign, AdvertisingFilters? filters)
    {
        filters ??= new();
        return [business, platform, campaign, "", (object?)filters.Gender?.ToString() ?? DBNull.Value,
            (object?)filters.MinimumAge ?? DBNull.Value, (object?)filters.MaximumAge ?? DBNull.Value,
            System.Text.Json.JsonSerializer.Serialize(filters.Provinces.Select(p => p.ToString()))];
    }

    public Task<int> Count(Guid business, bool platform, CancellationToken ct, AdvertisingFilters? filters = null) =>
        db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value " + Eligible + FilterSql,
            Parameters(business, platform, Guid.Empty, filters)).SingleAsync(ct);

    public Task<bool> StillEligible(Guid business, bool platform, Guid userId, string email, CancellationToken ct) =>
        db.Database.SqlQueryRaw<int>("SELECT 1 AS Value " + Eligible + " AND u.Id = {2} AND u.Email = {3}",
            business, platform, userId, email).AnyAsync(ct);

    public Task<int> Enqueue(Guid business, bool platform, Guid campaign, CancellationToken ct, AdvertisingFilters? filters = null) =>
        db.Database.ExecuteSqlRawAsync("""
            INSERT INTO advertising_deliveries
                (Id, CampaignId, UserId, Email, UnsubscribeToken, Status, NextAttemptUtc, Attempts)
            SELECT UUID(), {2}, u.Id, u.Email,
                LOWER(CONCAT_WS('-', HEX(RANDOM_BYTES(4)), HEX(RANDOM_BYTES(2)), HEX(RANDOM_BYTES(2)), HEX(RANDOM_BYTES(2)), HEX(RANDOM_BYTES(6)))),
                'Pending', UTC_TIMESTAMP(6), 0
            """ + "\n" + Eligible + FilterSql, Parameters(business, platform, campaign, filters), ct);
}
