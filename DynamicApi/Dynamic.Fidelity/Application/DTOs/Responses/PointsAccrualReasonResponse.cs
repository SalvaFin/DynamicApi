namespace Dynamic.Fidelity.Application.DTOs.Responses;

public sealed record PointsAccrualReasonResponse(
    Guid Id,
    Guid NegocioId,
    string Name,
    bool UniquePerCustomer,
    bool Active,
    bool IsDefault,
    decimal? DefaultAmountEuros,
    int? DefaultPoints,
    decimal? SuggestedAmountEuros);
