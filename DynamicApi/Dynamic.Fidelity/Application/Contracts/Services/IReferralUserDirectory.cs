namespace Dynamic.Fidelity.Application.Contracts.Services;

public record ReferralUser(Guid Id, string? Email, string? FirstName, string? DisplayName,
    bool IsActive, bool RegistrationCompleted, bool EmailConfirmed);

public interface IReferralUserDirectory
{
    Task<ReferralUser?> GetByIdAsync(Guid userId, CancellationToken ct);
    Task<ReferralUser?> GetByEmailAsync(string normalizedEmail, CancellationToken ct);
}
