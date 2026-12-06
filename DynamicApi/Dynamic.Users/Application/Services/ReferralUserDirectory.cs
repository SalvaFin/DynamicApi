using Dynamic.Fidelity.Application.Contracts.Services;
using Dynamic.Users.Application.Contracts.Repositories;
using Dynamic.Users.Domain.Entities;
using Dynamic.Users.Domain.Enums;

namespace Dynamic.Users.Application.Services;

public class ReferralUserDirectory(IUserRepository users) : IReferralUserDirectory
{
    public async Task<ReferralUser?> GetByIdAsync(Guid userId, CancellationToken ct)
        => Map(await users.GetByIdAsync(userId, ct));
    public async Task<ReferralUser?> GetByEmailAsync(string normalizedEmail, CancellationToken ct)
        => Map(await users.GetByEmailAsync(normalizedEmail, ct));
    private static ReferralUser? Map(UserAccount? user) => user is null ? null :
        new(user.Id, user.Email, user.FirstName, user.DisplayName, user.Status == UserStatus.Active,
            user.RegistrationCompleted, user.EmailConfirmed);
}
