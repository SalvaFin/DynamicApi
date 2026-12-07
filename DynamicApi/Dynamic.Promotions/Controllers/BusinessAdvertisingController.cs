using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using Dynamic.Fidelity.Domain.Entities;
using Dynamic.Fidelity.Domain.Enums;
using Dynamic.Fidelity.Infrastructure.Persistence;
using Dynamic.Negocios.Application.Contracts.Services;
using Dynamic.Negocios.Infrastructure.Persistence;
using Dynamic.Notify.Application.Options;
using Dynamic.Promotions.Application.Contracts;
using Dynamic.Promotions.Application.Options;
using Dynamic.Promotions.Application.Services;
using Dynamic.Promotions.Domain.Entities;
using Dynamic.Promotions.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace Dynamic.Promotions.Controllers;

public record AdvertisingDraft([Required, MaxLength(100)] string Name, [Required, MaxLength(160)] string Subject,
    EmailDesign Design, Guid? TicketId, Guid? Revision);
public record AdvertisingSend(Guid TemplateId, Guid Revision, Guid RequestId, bool Platform, AdvertisingFilters? Filters = null);
public record AdvertisingToggle(bool Enabled);

[ApiController]
[Authorize(Roles = "Admin,PropietarioNegocio")]
[Route("api/advertising/businesses/{negocioId:guid}")]
public class BusinessAdvertisingController(DynamicPromotionsDbContext db, DynamicNegociosDbContext negocios,
    DynamicFidelityDbContext fidelity, IPromotionService promotions, AdvertisingAudience audience,
    IOptions<SmtpOptions> smtp) : ControllerBase
{
    private Guid CurrentUser => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : Guid.Empty;
    private Task<bool> Allowed(Guid id, CancellationToken ct) =>
        promotions.CanManageCampaignsAsync(id, CurrentUser, User.IsInRole("Admin"), ct, requireCampaignPermission: true);
    private Task<bool> PlatformEnabled(Guid id, CancellationToken ct) =>
        db.AdvertisingPermissions.AnyAsync(x => x.NegocioId == id, ct);
    private IQueryable<Ticket> Tickets(Guid id) => fidelity.Tickets.AsNoTracking().Where(x =>
        x.NegocioId == id && x.EsPlantilla && x.Activo && x.CategoriaEnvioEspecial == CategoriaEnvioTicket.General &&
        x.ExpiresAtUtc > DateTime.UtcNow);

    [HttpGet]
    public async Task<IActionResult> Workspace(Guid negocioId, CancellationToken ct)
    {
        if (!await Allowed(negocioId, ct)) return Forbid();
        var business = await negocios.Negocios.AsNoTracking().SingleAsync(x => x.Id == negocioId, ct);
        var templates = await db.AdvertisingTemplates.AsNoTracking().Where(x => x.NegocioId == negocioId)
            .OrderBy(x => x.Name).ToListAsync(ct);
        return Ok(new {
            platformEnabled = await PlatformEnabled(negocioId, ct),
            emailEnabled = smtp.Value.Enabled && business.Activo && business.PermiteNotificacionesEmail,
            tickets = await Tickets(negocioId).OrderBy(x => x.Nombre).Select(x => new { x.Id, x.Nombre }).ToListAsync(ct),
            templates = templates.Select(x => new { x.Id, x.Name, x.Subject, design = JsonSerializer.Deserialize<EmailDesign>(x.DesignJson, AdvertisingEmail.Json), x.TicketId, x.Revision })
        });
    }

    [HttpGet("history")]
    public async Task<IActionResult> History(Guid negocioId, CancellationToken ct)
    {
        if (!await Allowed(negocioId, ct)) return Forbid();
        return Ok(await db.AdvertisingCampaigns.Where(x => x.NegocioId == negocioId)
            .OrderByDescending(x => x.CreatedAtUtc).Take(50).Select(x => new {
                x.Id, x.Subject, x.CreatedAtUtc, x.Platform, total = x.Deliveries.Count(),
                sent = x.Deliveries.Count(d => d.Status == "Sent"), failed = x.Deliveries.Count(d => d.Status == "Failed"),
                skipped = x.Deliveries.Count(d => d.Status == "Skipped"), claimed = x.Deliveries.Count(d => d.ClaimedUtc != null)
            }).ToListAsync(ct));
    }

    [HttpGet("permission")]
    public async Task<IActionResult> Permission(Guid negocioId, CancellationToken ct)
    {
        if (!await Allowed(negocioId, ct)) return Forbid();
        return Ok(new { enabled = await PlatformEnabled(negocioId, ct) });
    }

    [Authorize(Roles = "Admin")]
    [HttpPut("permission")]
    public async Task<IActionResult> SetPermission(Guid negocioId, AdvertisingToggle request, CancellationToken ct)
    {
        if (!await Allowed(negocioId, ct)) return NotFound();
        if (request.Enabled)
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO advertising_permissions (NegocioId) VALUES ({negocioId}) ON DUPLICATE KEY UPDATE NegocioId = VALUES(NegocioId)", ct);
        else
            await db.AdvertisingPermissions.Where(x => x.NegocioId == negocioId).ExecuteDeleteAsync(ct);
        return Ok(request);
    }

    [HttpPut("templates/{id:guid}")]
    [RequestSizeLimit(1000000)]
    public async Task<IActionResult> Save(Guid negocioId, Guid id, AdvertisingDraft draft, CancellationToken ct)
    {
        if (!await Allowed(negocioId, ct)) return Forbid();
        if (!AdvertisingEmail.Valid(draft.Design) || draft.Subject.Any(char.IsControl))
            return BadRequest(new { message = "Revisa el diseño. Los enlaces e imágenes deben usar HTTPS." });
        if (draft.TicketId is Guid ticket && !await Tickets(negocioId).AnyAsync(x => x.Id == ticket, ct))
            return BadRequest(new { message = "El ticket seleccionado ya no está disponible." });
        var template = await db.AdvertisingTemplates.SingleOrDefaultAsync(x => x.Id == id && x.NegocioId == negocioId, ct);
        if (template?.Revision != draft.Revision) return Conflict(new { message = "La plantilla ha cambiado. Vuelve a abrirla." });
        if (template is null) {
            template = new AdvertisingTemplate { Id = id, NegocioId = negocioId };
            db.Add(template);
        }
        template.Name = draft.Name.Trim();
        template.Subject = draft.Subject.Trim();
        template.DesignJson = JsonSerializer.Serialize(draft.Design, AdvertisingEmail.Json);
        template.TicketId = draft.TicketId;
        template.Revision = Guid.NewGuid();
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Conflict(new { message = "Otro editor ha actualizado la plantilla." }); }
        catch (DbUpdateException e) when (e.InnerException is MySqlException { Number: 1062 })
        { return Conflict(new { message = "El identificador ya está en uso. Abre la plantilla de nuevo." }); }
        return Ok(new { template.Revision });
    }

    [HttpPost("images")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> Upload(Guid negocioId, IFormFile file, [FromServices] INegocioMediaStorageService media,
        [FromServices] IOptions<PromotionEmailOptions> options, CancellationToken ct)
    {
        if (!await Allowed(negocioId, ct)) return Forbid();
        if (!await IsEmailImage(file, ct))
            return BadRequest(new { message = "Usa una imagen JPG, PNG, GIF o WebP." });
        var saved = await media.SaveImageAsync(negocioId, "publicidad", file, ct);
        return saved.Succeeded ? Ok(new { url = options.Value.PublicApiBaseUrl.TrimEnd('/') + saved.Data })
            : BadRequest(new { message = saved.ErrorMessage });
    }

    private static async Task<bool> IsEmailImage(IFormFile file, CancellationToken ct)
    {
        if (file.Length < 12) return false;
        byte[] header = new byte[12];
        await using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(header, ct);
        return Path.GetExtension(file.FileName).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => header[0] == 0xff && header[1] == 0xd8 && header[2] == 0xff,
            ".png" => header.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            ".gif" => header.AsSpan(0, 6).SequenceEqual("GIF87a"u8) || header.AsSpan(0, 6).SequenceEqual("GIF89a"u8),
            ".webp" => header.AsSpan(0, 4).SequenceEqual("RIFF"u8) && header.AsSpan(8, 4).SequenceEqual("WEBP"u8),
            _ => false
        };
    }

    [HttpGet("audience")]
    public async Task<IActionResult> Count(Guid negocioId, [FromQuery] bool platform, [FromQuery] AdvertisingFilters filters, CancellationToken ct)
    {
        if (!await Allowed(negocioId, ct) || platform && !await PlatformEnabled(negocioId, ct)) return Forbid();
        return Ok(new { count = await audience.Count(negocioId, platform, ct, filters) });
    }

    [HttpPost("campaigns")]
    public async Task<IActionResult> Send(Guid negocioId, AdvertisingSend request, CancellationToken ct)
    {
        if (!await Allowed(negocioId, ct) || request.Platform && !await PlatformEnabled(negocioId, ct)) return Forbid();
        if (request.RequestId == Guid.Empty) return BadRequest();
        string filtersJson = (request.Filters ?? new()).Snapshot();
        async Task<IActionResult?> Replay()
        {
            var previous = await db.AdvertisingCampaigns.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.RequestId, ct);
            if (previous is null) return null;
            return previous.NegocioId == negocioId && previous.CreatedBy == CurrentUser && previous.Platform == request.Platform &&
                previous.TemplateId == request.TemplateId && previous.Revision == request.Revision &&
                (previous.FiltersJson ?? new AdvertisingFilters().Snapshot()) == filtersJson
                ? Accepted(new { previous.Id }) : Conflict(new { message = "La solicitud ya se ha utilizado." });
        }
        if (await Replay() is { } prior) return prior;
        var business = await negocios.Negocios.AsNoTracking().SingleAsync(x => x.Id == negocioId, ct);
        if (!smtp.Value.Enabled || !business.Activo || !business.PermiteNotificacionesEmail)
            return Conflict(new { message = "El envío de correo está desactivado." });
        var template = await db.AdvertisingTemplates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.TemplateId && x.NegocioId == negocioId, ct);
        if (template is null || template.Revision != request.Revision)
            return Conflict(new { message = "Vuelve a abrir la última versión de la plantilla." });
        var ticket = template.TicketId.HasValue ? await Tickets(negocioId).SingleOrDefaultAsync(x => x.Id == template.TicketId, ct) : null;
        if (template.TicketId.HasValue && ticket is null) return Conflict(new { message = "El ticket ya no está disponible." });
        var campaign = new AdvertisingCampaign {
            FiltersJson = filtersJson,
            Id = request.RequestId, NegocioId = negocioId, CreatedBy = CurrentUser, TemplateId = template.Id,
            Revision = template.Revision, Subject = template.Subject, DesignJson = template.DesignJson, Platform = request.Platform,
            BusinessName = business.NombreComercial, TicketJson = ticket is null ? null : JsonSerializer.Serialize(ticket), CreatedAtUtc = DateTime.UtcNow
        };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Add(campaign);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is MySqlException { Number: 1062 })
        {
            await tx.RollbackAsync(ct);
            return await Replay() ?? Conflict();
        }
        int count = await audience.Enqueue(negocioId, request.Platform, campaign.Id, ct, request.Filters);
        if (count == 0) return Conflict(new { message = "No hay destinatarios que puedan recibir este correo." });
        await tx.CommitAsync(ct);
        return Accepted(new { campaign.Id, count });
    }
}
