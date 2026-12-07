using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Dynamic.Users.Domain.Enums;

namespace Dynamic.Promotions.Application.Services;

public sealed class AdvertisingFilters : IValidatableObject
{
    public UserGender? Gender { get; set; }
    [Range(0, 130)] public int? MinimumAge { get; set; }
    [Range(0, 130)] public int? MaximumAge { get; set; }
    public SpanishProvince[] Provinces { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MinimumAge > MaximumAge)
            yield return new ValidationResult("La edad máxima debe ser igual o mayor que la mínima.");
        if (Gender.HasValue && !Enum.IsDefined(Gender.Value) ||
            Provinces is null || Provinces.Any(p => !Enum.IsDefined(p)))
            yield return new ValidationResult("Selecciona un sexo y provincias válidos.");
    }

    public string Snapshot() => JsonSerializer.Serialize(new {
        Gender, MinimumAge, MaximumAge, Provinces = Provinces.Distinct().Order().ToArray()
    });
}
