using Dynamic.Notify.Application.Contracts;
using Dynamic.Notify.Infrastructure.Realtime;
using Dynamic.Users.Application.Contracts.Repositories;
using Dynamic.Users.Domain.Entities;
using Dynamic.Users.Domain.Enums;
using Dynamic.Users.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dynamic.Users.Infrastructure.Repositories;

public class UserSessionRepository : IUserSessionRepository, IUserEventRecipientResolver
{
    private readonly DynamicUsersDbContext _dbContext;

    public UserSessionRepository(DynamicUsersDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<UserSession?> GetByIdAsync(Guid sessionId, CancellationToken cancellationToken = default)
        => _dbContext.UserSessions
            .Include(session => session.User)
            .Include(session => session.UserDevice)
            .FirstOrDefaultAsync(session => session.Id == sessionId, cancellationToken);

    public Task<UserRole?> GetActiveRoleAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken = default)
        => ActiveAuthSessions(userId)
            .Where(session => session.Id == sessionId)
            .Select(session => (UserRole?)session.User.Role)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> GetRecipientsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var sessions = await ActiveAuthSessions(userId)
            .Select(session => new { session.Id, session.User.Role })
            .ToListAsync(cancellationToken);
        return sessions.Select(session => AuthenticatedUserIdProvider.GetSessionKey(session.Id, session.Role.ToString())).ToArray();
    }

    private IQueryable<UserSession> ActiveAuthSessions(Guid userId)
    {
        DateTime now = DateTime.UtcNow;
        return _dbContext.UserSessions.Where(session =>
            session.UserId == userId &&
            session.RevokedAtUtc == null &&
            session.RefreshTokenExpiresAtUtc > now &&
            session.User.Status == UserStatus.Active &&
            session.User.RegistrationCompleted);
    }

    public Task<UserSession?> GetByRefreshTokenHashAsync(string refreshTokenHash, CancellationToken cancellationToken = default)
        => _dbContext.UserSessions
            .Include(session => session.User)
            .Include(session => session.UserDevice)
            .FirstOrDefaultAsync(session => session.RefreshTokenHash == refreshTokenHash, cancellationToken);

    public async Task<IReadOnlyCollection<UserSession>> GetActiveByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        DateTime now = DateTime.UtcNow;

        return await _dbContext.UserSessions
            .Include(session => session.UserDevice)
            .Where(session => session.UserId == userId &&
                              session.RevokedAtUtc == null &&
                              session.RefreshTokenExpiresAtUtc > now)
            .OrderByDescending(session => session.LastSeenAtUtc)
            .ToListAsync(cancellationToken);
    }

    public Task AddAsync(UserSession session, CancellationToken cancellationToken = default)
        => _dbContext.UserSessions.AddAsync(session, cancellationToken).AsTask();

    public void Update(UserSession session)
        => _dbContext.UserSessions.Update(session);
}
