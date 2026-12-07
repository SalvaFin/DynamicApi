using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Dynamic.Fidelity.Application.DTOs.Responses;
using Dynamic.Fidelity.Application.Services;
using Dynamic.Fidelity.Domain.Entities;
using Dynamic.Fidelity.Infrastructure.Persistence;
using Dynamic.Negocios.Domain.Enums;
using Dynamic.Negocios.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Dynamic.Fidelity.Controllers;

public sealed class SavePointsAccrualReasonRequest
{
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    public bool UniquePerCustomer { get; set; }
    public bool Active { get; set; } = true;
    public decimal? DefaultAmountEuros { get; set; }
    public int? DefaultPoints { get; set; }
}

[ApiController]
[Authorize(Policy = "BusinessStaffAuth")]
[Route("api/fidelity/negocios/{negocioId:guid}/points-accrual-reasons")]
public sealed class PointsAccrualReasonsController(DynamicFidelityDbContext db,
    DynamicNegociosDbContext negocios, PointsAccrualReasonService reasons) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(Guid negocioId, bool includeInactive, CancellationToken cancellationToken)
    {
        if (!await CanAccessAsync(negocioId, includeInactive, cancellationToken)) return Forbid();
        var availableReasons = await reasons.ListAsync(negocioId, includeInactive, cancellationToken);
        decimal? ratio = availableReasons.Any(reason => reason.DefaultPoints.HasValue)
            ? await GetRatioAsync(negocioId, cancellationToken) : null;
        return Ok(availableReasons.Select(reason => ToResponse(reason, ratio)).ToArray());
    }

    [HttpPost]
    public async Task<IActionResult> Create(Guid negocioId, SavePointsAccrualReasonRequest input,
        CancellationToken cancellationToken)
    {
        if (!await CanAccessAsync(negocioId, true, cancellationToken)) return Forbid();
        decimal? ratio = input.DefaultPoints.HasValue ? await GetRatioAsync(negocioId, cancellationToken) : null;
        string? error = await ValidateAsync(negocioId, null, input, ratio, cancellationToken);
        if (error is not null) return BadRequest(new { message = error });
        PointsAccrualReason reason = new() { Id = Guid.NewGuid(), NegocioId = negocioId };
        db.PointsAccrualReasons.Add(reason);
        return await SaveAsync(reason, input, ratio, true, cancellationToken);
    }

    [HttpPut("{reasonId:guid}")]
    public async Task<IActionResult> Update(Guid negocioId, Guid reasonId, SavePointsAccrualReasonRequest input,
        CancellationToken cancellationToken)
    {
        if (!await CanAccessAsync(negocioId, true, cancellationToken)) return Forbid();
        if (reasonId == negocioId && (!input.Active || input.Name.Trim() != PointsAccrualReason.DefaultName))
            return BadRequest(new { message = "Paso por caja es el motivo por defecto y debe permanecer activo con ese nombre." });
        decimal? ratio = input.DefaultPoints.HasValue ? await GetRatioAsync(negocioId, cancellationToken) : null;
        string? error = await ValidateAsync(negocioId, reasonId, input, ratio, cancellationToken);
        if (error is not null) return BadRequest(new { message = error });
        PointsAccrualReason? reason = await db.PointsAccrualReasons.SingleOrDefaultAsync(x =>
            x.Id == reasonId && x.NegocioId == negocioId, cancellationToken);
        if (reason is null)
        {
            if (reasonId != negocioId) return NotFound();
            reason = PointsAccrualReason.Default(negocioId);
            db.PointsAccrualReasons.Add(reason);
        }
        return await SaveAsync(reason, input, ratio, false, cancellationToken);
    }

    private async Task<IActionResult> SaveAsync(PointsAccrualReason reason, SavePointsAccrualReasonRequest input,
        decimal? ratio, bool created, CancellationToken ct)
    {
        reason.Name = input.Name.Trim();
        reason.UniquePerCustomer = input.UniquePerCustomer;
        reason.Active = input.Active;
        reason.DefaultAmountEuros = input.DefaultAmountEuros;
        reason.DefaultPoints = input.DefaultPoints;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlConnector.MySqlException { Number: 1062 })
        {
            return Conflict(new { message = "El motivo ya existe o ha cambiado. Recarga la configuración y vuelve a intentarlo." });
        }
        PointsAccrualReasonResponse response = ToResponse(reason, ratio);
        return created ? CreatedAtAction(nameof(List), new { negocioId = reason.NegocioId }, response) : Ok(response);
    }

    private async Task<string?> ValidateAsync(Guid negocioId, Guid? reasonId,
        SavePointsAccrualReasonRequest input, decimal? ratio, CancellationToken ct)
    {
        string name = input.Name.Trim();
        if (name.Length is < 1 or > 120) return "Introduce un nombre de motivo de entre 1 y 120 caracteres.";
        if (input.DefaultAmountEuros is decimal amount)
        {
            if (input.DefaultPoints.HasValue) return "Configura el valor en euros o en puntos.";
            if (amount <= 0 || amount > PointsAccrualReasonService.MaximumSuggestedAmountEuros || decimal.Round(amount, 2) != amount)
                return "Introduce un importe entre 0,01 y 100.000 € con un máximo de dos decimales.";
        }
        if (input.DefaultPoints is int points && PointsAccrualReasonService.ConvertPointsToSuggestedEuros(points, ratio) is null)
            return "Introduce puntos positivos que tengan un equivalente en euros con la conversión del negocio.";
        if (reasonId != negocioId && name.Equals(PointsAccrualReason.DefaultName, StringComparison.OrdinalIgnoreCase) ||
            await db.PointsAccrualReasons.AnyAsync(x => x.NegocioId == negocioId && x.Id != reasonId &&
                x.Name.ToUpper() == name.ToUpper(), ct)) return "Ya existe un motivo con ese nombre en este negocio.";
        return null;
    }

    private Task<decimal?> GetRatioAsync(Guid negocioId, CancellationToken ct) =>
        negocios.Negocios.Where(x => x.Id == negocioId)
            .Select(x => x.RatioConversionEurosAPuntos).SingleOrDefaultAsync(ct);

    private static PointsAccrualReasonResponse ToResponse(PointsAccrualReason reason, decimal? ratio) =>
        new(reason.Id, reason.NegocioId, reason.Name, reason.UniquePerCustomer, reason.Active, reason.IsDefault,
            reason.DefaultAmountEuros, reason.DefaultPoints, reason.DefaultAmountEuros ??
            (reason.DefaultPoints is int points ? PointsAccrualReasonService.ConvertPointsToSuggestedEuros(points, ratio) : null));

    private async Task<bool> CanAccessAsync(Guid negocioId, bool edit, CancellationToken ct)
    {
        string? claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(claim, out Guid userId)) return false;
        if (!await negocios.Negocios.AnyAsync(x => x.Id == negocioId && !x.IsDeleted, ct)) return false;
        if (User.IsInRole("Admin")) return true;
        DateTime now = DateTime.UtcNow;
        return await negocios.NegociosUsuariosVinculaciones.AsNoTracking().AnyAsync(x =>
            x.NegocioId == negocioId && x.UserId == userId && x.Activa && !x.RevokedAtUtc.HasValue &&
            (!x.FechaInicioUtc.HasValue || x.FechaInicioUtc <= now) &&
            (!x.FechaFinUtc.HasValue || x.FechaFinUtc >= now) &&
            (edit ? x.TipoVinculacion == TipoVinculacionNegocioUsuario.Propietario && x.PuedeGestionarNegocio :
                x.PuedeGestionarNegocio || x.PuedeGestionarPuntos || x.PuedeValidarTickets ||
                x.TipoVinculacion == TipoVinculacionNegocioUsuario.Propietario ||
                x.TipoVinculacion == TipoVinculacionNegocioUsuario.Gerente), ct);
    }
}
