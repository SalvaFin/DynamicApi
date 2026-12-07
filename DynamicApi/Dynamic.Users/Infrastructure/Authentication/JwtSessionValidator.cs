using System.Security.Claims;
using Dynamic.Users.Application.Contracts.Repositories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;

namespace Dynamic.Users.Infrastructure.Authentication;

public static class JwtSessionValidator
{
    public static async Task ValidateAsync(TokenValidatedContext context)
    {
        ClaimsPrincipal? principal = context.Principal;
        if (principal is null ||
            !Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub"), out Guid userId) ||
            !Guid.TryParse(principal.FindFirstValue("session_id"), out Guid sessionId))
        {
            context.Fail("La sesión no es válida.");
            return;
        }

        var sessions = context.HttpContext.RequestServices.GetRequiredService<IUserSessionRepository>();
        var role = await sessions.GetActiveRoleAsync(userId, sessionId, context.HttpContext.RequestAborted);
        if (role is null || !principal.IsInRole(role.Value.ToString()))
        {
            context.Fail("La sesión ya no está activa.");
        }
    }
}
