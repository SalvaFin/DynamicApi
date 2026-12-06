using System.Security.Claims;
using Dynamic.Fidelity.Application.DTOs.Requests;
using Dynamic.Fidelity.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dynamic.Fidelity.Controllers;

[ApiController, Authorize]
[Route("api/users/me/businesses/{negocioId:guid}/referrals")]
public class ReferralsController(ReferralService referrals) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetOffer(Guid negocioId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out Guid userId)) return Unauthorized();
        var result = await referrals.GetOfferAsync(negocioId, userId, ct);
        if (!result.Succeeded) return StatusCode(403, new { message = result.ErrorMessage });
        return Ok(new { ticket = result.Data });
    }

    [HttpPost]
    public async Task<IActionResult> Invite(Guid negocioId, InviteFriendRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out Guid userId)) return Unauthorized();
        var result = await referrals.InviteAsync(negocioId, userId, request.Email, ct);
        if (!result.Succeeded) return StatusCode(result.ErrorCode switch { "forbidden" => 403, "conflict" => 409, _ => 400 }, new { message = result.ErrorMessage });
        return Ok(new { invitationId = result.Data, message = "Invitación preparada. Enviaremos el regalo por correo a tu amigo. Recibirás el mismo ticket cuando lo use en el local." });
    }
}
