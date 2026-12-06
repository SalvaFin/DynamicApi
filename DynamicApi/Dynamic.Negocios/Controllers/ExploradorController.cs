using System.ComponentModel.DataAnnotations;
using Dynamic.Negocios.Application.Mappings;
using Dynamic.Negocios.Domain.Entities;
using Dynamic.Negocios.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Dynamic.Negocios.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/negocios/explorar")]
public class ExploradorController(DynamicNegociosDbContext db) : ControllerBase
{
    private const double RadioKm = 5;
    private const int MaxLocales = 20;
    private const int MaxSugerenciasPorTipo = 6;
    private static readonly StringComparer Comparador = StringComparer.OrdinalIgnoreCase;

    private IQueryable<Negocio> Publicados => db.Negocios.AsNoTracking()
        .Where(n => !n.IsDeleted && n.Activo && n.PublicadoPortal);

    [HttpGet("cercanos")]
    public async Task<ActionResult<LocalCercano[]>> Cercanos(
        [FromQuery, Required, Range(-90, 90)] decimal? latitud,
        [FromQuery, Required, Range(-180, 180)] decimal? longitud,
        [FromQuery] string[] tags, CancellationToken cancellationToken)
    {
        decimal lat = latitud!.Value;
        decimal lon = longitud!.Value;
        // Una franja ligeramente mayor que el radio reduce las filas sin perder puntos en el antimeridiano.
        decimal margenLatitud = (decimal)RadioKm / 110m;
        var candidatos = await Publicados
            .Where(n => n.Latitud >= lat - margenLatitud && n.Latitud <= lat + margenLatitud
                && n.Latitud >= -90 && n.Latitud <= 90 && n.Longitud >= -180 && n.Longitud <= 180)
            .Select(n => new { n.SlugPortal, n.NombreComercial, n.CategoriaPrincipal, n.DireccionLinea1,
                n.Etiquetas, Latitud = n.Latitud!.Value, Longitud = n.Longitud!.Value })
            .ToListAsync(cancellationToken);

        var seleccion = SepararTags(string.Join(",", tags)).ToHashSet(Comparador);
        return candidatos.Select(n => new LocalCercano(n.SlugPortal, n.NombreComercial, n.CategoriaPrincipal,
                n.DireccionLinea1, SepararTags(n.Etiquetas).Distinct(Comparador).ToArray(), n.Latitud, n.Longitud,
                NegocioLocationExtensions.DistanceKm(lat, lon, n.Latitud, n.Longitud)))
            .Where(n => n.DistanciaKm <= RadioKm && seleccion.IsSubsetOf(n.Tags))
            .OrderBy(n => n.DistanciaKm).ThenBy(n => n.NombreComercial, Comparador).ThenBy(n => n.SlugPortal)
            .Take(MaxLocales).ToArray();
    }

    [HttpGet("sugerencias")]
    public async Task<ActionResult<SugerenciasExplorador>> Sugerencias(
        [FromQuery, Required, MaxLength(120)] string q, CancellationToken cancellationToken)
    {
        string termino = q.Trim().TrimStart('#').Trim();
        if (termino.Length == 0) return new SugerenciasExplorador([], []);

        string busqueda = termino.ToLowerInvariant();
        var locales = await Publicados.Where(n => n.NombreComercial.ToLower().Contains(busqueda))
            .OrderByDescending(n => n.NombreComercial.ToLower().StartsWith(busqueda)).ThenBy(n => n.NombreComercial).ThenBy(n => n.SlugPortal)
            .Select(n => new SugerenciaLocal(n.SlugPortal, n.NombreComercial, n.CategoriaPrincipal))
            .Take(MaxSugerenciasPorTipo).ToArrayAsync(cancellationToken);

        var etiquetas = await Publicados.Where(n => n.Etiquetas != null && n.Etiquetas.ToLower().Contains(busqueda))
            .Select(n => n.Etiquetas).Distinct().ToListAsync(cancellationToken);
        var tags = etiquetas.SelectMany(SepararTags)
            .Where(t => t.Contains(termino, StringComparison.OrdinalIgnoreCase)).Distinct(Comparador)
            .OrderByDescending(t => Comparador.Equals(t, termino))
            .ThenByDescending(t => t.StartsWith(termino, StringComparison.OrdinalIgnoreCase))
            .ThenBy(t => t, Comparador).Take(MaxSugerenciasPorTipo).ToArray();
        return new SugerenciasExplorador(locales, tags);
    }

    private static IEnumerable<string> SepararTags(string? etiquetas) =>
        (etiquetas ?? "").Split([',', ';', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.TrimStart('#').Trim()).Where(t => t.Length > 0);
}

public record SugerenciaLocal(string SlugPortal, string NombreComercial, string? CategoriaPrincipal);
public record SugerenciasExplorador(SugerenciaLocal[] Locales, string[] Tags);
public record LocalCercano(string SlugPortal, string NombreComercial, string? CategoriaPrincipal, string? DireccionLinea1,
    string[] Tags, decimal Latitud, decimal Longitud, double DistanciaKm);
