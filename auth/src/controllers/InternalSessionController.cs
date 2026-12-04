using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Auth;
using Auth.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Auth.Controllers;

[ApiController]
[Route("internal/auth/session")]
[Authorize]
public sealed class InternalSessionController(UserManager<ApplicationUser> users, AuthSessions sessions, IConfiguration config) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Validate()
    {
        if (Request.Headers["x-api-key"] != config["INTERNAL_API_KEY"]) return Unauthorized();
        if (!long.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id)
            || !Guid.TryParse(User.FindFirstValue("sid"), out var family)) return Unauthorized();
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null || !user.IsActive || !await sessions.IsFamilyActiveAsync(id, family)) return Unauthorized();
        return NoContent();
    }
}
