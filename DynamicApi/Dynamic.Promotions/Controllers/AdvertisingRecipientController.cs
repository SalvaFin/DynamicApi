using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Dynamic.Fidelity.Application.Services;
using Dynamic.Fidelity.Domain.Entities;
using Dynamic.Fidelity.Domain.Enums;
using Dynamic.Fidelity.Infrastructure.Persistence;
using Dynamic.Promotions.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Dynamic.Promotions.Controllers;

[ApiController]
[Authorize]
[Route("api/advertising")]
public class AdvertisingRecipientController(DynamicPromotionsDbContext db, DynamicFidelityDbContext fidelity) : ControllerBase
{
    private Guid UserId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : Guid.Empty;

    [HttpGet("me/preference")]
    public async Task<IActionResult> Preference(CancellationToken ct) =>
        Ok(new { enabled = await db.AdvertisingPlatformOptIns.AnyAsync(x => x.UserId == UserId, ct) });

    [HttpPut("me/preference")]
    public async Task<IActionResult> SetPreference(AdvertisingToggle request, CancellationToken ct)
    {
        if (UserId == Guid.Empty) return Unauthorized();
        if (request.Enabled)
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO advertising_platform_optins (UserId, AcceptedUtc) VALUES ({UserId}, UTC_TIMESTAMP(6)) ON DUPLICATE KEY UPDATE UserId = VALUES(UserId)", ct);
        else await db.AdvertisingPlatformOptIns.Where(x => x.UserId == UserId).ExecuteDeleteAsync(ct);
        return Ok(request);
    }

    [HttpPost("me/claims/{id:guid}")]
    public async Task<IActionResult> Claim(Guid id, CancellationToken ct)
    {
        var delivery = await db.AdvertisingDeliveries.AsNoTracking().Where(x => x.Id == id && x.UserId == UserId)
            .Select(x => new { x.ClaimedUtc, x.Status, x.Campaign.TicketJson }).SingleOrDefaultAsync(ct);
        if (delivery?.TicketJson is null) return NotFound(new { message = "Este enlace no corresponde a un ticket de tu cuenta." });
        if (delivery.ClaimedUtc.HasValue) return Ok(new { ticketId = id });
        if (delivery.Status is not ("Sent" or "Processing")) return Conflict(new { message = "El envío aún no está disponible." });
        var template = JsonSerializer.Deserialize<Ticket>(delivery.TicketJson)!;
        var now = DateTime.UtcNow;
        if (template.ExpiresAtUtc <= now || !await fidelity.Tickets.AnyAsync(x =>
            x.Id == template.Id && x.NegocioId == template.NegocioId && x.EsPlantilla && x.Activo, ct))
            return Conflict(new { message = "Este ticket ha caducado o el negocio lo ha retirado." });

        // Both tables live in the shared database. Acquire the delivery row and issue the ticket in one transaction.
        await using var tx = await fidelity.Database.BeginTransactionAsync(ct);
        int obtained = await fidelity.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE advertising_deliveries SET ClaimedUtc = {now} WHERE Id = {id} AND UserId = {UserId} AND ClaimedUtc IS NULL", ct);
        if (obtained == 1)
        {
            var assigned = TicketService.BuildAssignedTicket(template, UserId, now);
            assigned.Id = id;
            assigned.Tipo = TipoTicket.Promocion;
            assigned.PuntosCoste = null;
            assigned.Publicado = false;
            assigned.CodigoVisible = $"PUB-{id:N}"[..20];
            fidelity.Tickets.Add(assigned);
            await fidelity.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Ok(new { ticketId = id });
    }

    [AllowAnonymous]
    [HttpGet("unsubscribe/{token:guid}")]
    public async Task<IActionResult> ConfirmUnsubscribe(Guid token, CancellationToken ct)
    {
        var name = await db.AdvertisingDeliveries.Where(x => x.UnsubscribeToken == token)
            .Select(x => x.Campaign.BusinessName).SingleOrDefaultAsync(ct);
        if (name is null) return NotFound();
        return Page($"Dar de baja la publicidad de {WebUtility.HtmlEncode(name)}",
            "<form method=\"post\"><button>Confirmar baja</button></form>");
    }

    [AllowAnonymous]
    [HttpPost("unsubscribe/{token:guid}")]
    public async Task<IActionResult> Unsubscribe(Guid token, CancellationToken ct)
    {
        var recipient = await db.AdvertisingDeliveries.Where(x => x.UnsubscribeToken == token)
            .Select(x => new { x.Campaign.NegocioId, x.UserId }).SingleOrDefaultAsync(ct);
        if (recipient is null) return NotFound();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO advertising_unsubscribes (NegocioId, UserId) VALUES ({recipient.NegocioId}, {recipient.UserId})
            ON DUPLICATE KEY UPDATE UserId = VALUES(UserId)
            """, ct);
        return Page("Baja confirmada", "<p>Ya no recibirás correos de publicidad de este negocio.</p>");
    }

    private ContentResult Page(string heading, string body) =>
        Content($"""
            <!doctype html><html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width">
            <meta name="referrer" content="no-referrer"><title>Publicidad · Dynamic</title></head>
            <body style="font:16px system-ui;background:#15121c;color:white;padding:8vw"><main><h1>{heading}</h1>{body}</main></body></html>
            """, "text/html; charset=utf-8");
}
