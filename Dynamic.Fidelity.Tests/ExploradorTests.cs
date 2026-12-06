using Dynamic.Negocios.Controllers;
using Dynamic.Negocios.Domain.Entities;
using Dynamic.Negocios.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Dynamic.Fidelity.Tests;

public class ExploradorTests
{
    private static DynamicNegociosDbContext Database() => new(new DbContextOptionsBuilder<DynamicNegociosDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static Negocio Local(string nombre, decimal? lat, string tags) => new()
    {
        Id = Guid.NewGuid(), NombreComercial = nombre, SlugPortal = nombre.ToLowerInvariant(),
        Latitud = lat, Longitud = 0, Etiquetas = tags, Activo = true, PublicadoPortal = true
    };

    [Fact]
    public async Task Cercanos_FiltersBeforeTakingNearestTwenty_WithoutRoundingBoundary()
    {
        await using var db = Database();
        for (int i = 25; i >= 1; i--) db.Add(Local($"Local{i}", i / 10000m, "tacos, vegano"));
        db.Add(Local("Coincide", .04495m, "#Taco | VEGANO"));
        db.Add(Local("Fuera", .04498m, "taco;vegano")); // 5.001 km
        db.Add(Local("UnaEtiqueta", .001m, "taco"));
        db.Add(Local("SinUbicacion", null, "taco,vegano"));
        var oculto = Local("Oculto", 0, "taco,vegano");
        oculto.PublicadoPortal = false;
        db.Add(oculto);
        await db.SaveChangesAsync();
        var controller = new ExploradorController(db);
        var inicial = (await controller.Cercanos(0, 0, [], default)).Value!;
        Assert.Equal(20, inicial.Length);
        Assert.Equal("Local1", inicial[0].NombreComercial);
        Assert.Equal(inicial.OrderBy(n => n.DistanciaKm), inicial);
        Assert.DoesNotContain(inicial, n => n.NombreComercial == "Coincide");
        var filtrados = (await controller.Cercanos(0, 0, ["taco", "vegano"], default)).Value!;
        Assert.Equal("Coincide", Assert.Single(filtrados).NombreComercial);
    }

    [Fact]
    public async Task Sugerencias_ReturnsPublishedNamesAndDistinctMatchingTagsAcrossCatalogue()
    {
        await using var db = Database();
        db.Add(Local("TacoBell", 45m, "Restaurante"));
        db.Add(Local("Cantina", null, "#TACO, cena"));
        db.Add(Local("Bar", 20m, "taco"));
        var oculto = Local("TacoPrivado", 10m, "taco secreto");
        oculto.Activo = false;
        db.Add(oculto);
        await db.SaveChangesAsync();
        var result = (await new ExploradorController(db).Sugerencias("taco", default)).Value!;
        Assert.Equal("TacoBell", Assert.Single(result.Locales).NombreComercial);
        Assert.Equal("taco", Assert.Single(result.Tags), ignoreCase: true);
    }
}
