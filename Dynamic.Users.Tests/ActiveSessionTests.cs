using System.Security.Claims;
using Dynamic.Notify.Infrastructure.Realtime;
using Dynamic.Users.Application.Contracts.Repositories;
using Dynamic.Users.Domain.Entities;
using Dynamic.Users.Domain.Enums;
using Dynamic.Users.Infrastructure.Authentication;
using Dynamic.Users.Infrastructure.Persistence;
using Dynamic.Users.Infrastructure.Repositories;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dynamic.Users.Tests;

public sealed class ActiveSessionTests : IDisposable
{
    private readonly DynamicUsersDbContext _db = new(new DbContextOptionsBuilder<DynamicUsersDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Theory]
    [InlineData(UserStatus.Active, true, false, false, true)]
    [InlineData(UserStatus.Active, true, true, false, false)]
    [InlineData(UserStatus.Active, true, false, true, false)]
    [InlineData(UserStatus.Active, false, false, false, false)]
    [InlineData(UserStatus.Disabled, true, false, false, false)]
    [InlineData(UserStatus.Deleted, true, false, false, false)]
    [InlineData(UserStatus.Locked, true, false, false, false)]
    public async Task HttpAndRealtimeOnlyAcceptActiveSessions(
        UserStatus status, bool completed, bool revoked, bool expired, bool allowed)
    {
        var user = new UserAccount
        {
            Id = Guid.NewGuid(),
            UserName = "customer",
            NormalizedUserName = "CUSTOMER",
            Status = status,
            Role = UserRole.User,
            RegistrationCompleted = completed
        };
        var session = new UserSession
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            User = user,
            JwtId = Guid.NewGuid().ToString("N"),
            RefreshTokenHash = Guid.NewGuid().ToString("N"),
            RevokedAtUtc = revoked ? DateTime.UtcNow : null,
            RefreshTokenExpiresAtUtc = DateTime.UtcNow.AddHours(expired ? -1 : 1)
        };
        _db.UserSessions.Add(session);
        await _db.SaveChangesAsync();

        var repository = new UserSessionRepository(_db);
        Assert.Equal(allowed ? UserRole.User : null, await repository.GetActiveRoleAsync(user.Id, session.Id));
        Assert.Null(await repository.GetActiveRoleAsync(Guid.NewGuid(), session.Id));
        Assert.Null(await repository.GetActiveRoleAsync(user.Id, Guid.NewGuid()));
        using var services = new ServiceCollection()
            .AddSingleton<IUserSessionRepository>(repository)
            .BuildServiceProvider();
        Assert.Equal(allowed, await CanAuthenticateAsync(services, user.Id, session.Id, UserRole.User));
        Assert.False(await CanAuthenticateAsync(services, user.Id, null, UserRole.User));

        var recipients = await repository.GetRecipientsAsync(user.Id);
        if (allowed)
        {
            Assert.Equal(AuthenticatedUserIdProvider.GetSessionKey(session.Id, nameof(UserRole.User)), Assert.Single(recipients));

            user.Role = UserRole.Admin;
            await _db.SaveChangesAsync();
            Assert.Equal(UserRole.Admin, await repository.GetActiveRoleAsync(user.Id, session.Id));
            Assert.False(await CanAuthenticateAsync(services, user.Id, session.Id, UserRole.User));
            Assert.True(await CanAuthenticateAsync(services, user.Id, session.Id, UserRole.Admin));
            Assert.Equal(AuthenticatedUserIdProvider.GetSessionKey(session.Id, nameof(UserRole.Admin)),
                Assert.Single(await repository.GetRecipientsAsync(user.Id)));
        }
        else
        {
            Assert.Empty(recipients);
        }
    }

    private static async Task<bool> CanAuthenticateAsync(
        IServiceProvider services, Guid userId, Guid? sessionId, UserRole role)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(ClaimTypes.Role, role.ToString())
        };
        if (sessionId.HasValue)
        {
            claims.Add(new Claim("session_id", sessionId.Value.ToString()));
        }

        var context = new TokenValidatedContext(
            new DefaultHttpContext { RequestServices = services },
            new AuthenticationScheme("Bearer", null, typeof(JwtBearerHandler)),
            new JwtBearerOptions())
        {
            Principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"))
        };
        await JwtSessionValidator.ValidateAsync(context);
        return context.Result?.Failure is null;
    }

    public void Dispose() => _db.Dispose();
}
