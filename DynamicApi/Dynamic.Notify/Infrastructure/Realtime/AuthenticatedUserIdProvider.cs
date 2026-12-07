using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;

namespace Dynamic.Notify.Infrastructure.Realtime;

public class AuthenticatedUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection)
    {
        string? role = connection.User?.FindFirstValue(ClaimTypes.Role);
        return role is not null && Guid.TryParse(connection.User?.FindFirstValue("session_id"), out Guid sessionId)
            ? GetSessionKey(sessionId, role)
            : null;
    }

    public static string GetSessionKey(Guid sessionId, string role) => $"{sessionId:D}:{role}";
}
