using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Bus.Api;

public static class StaffAccess
{
    public static async Task<IResult?> RequireAsync(HttpRequest request, IHttpClientFactory clients, string role)
    {
        if (request.HttpContext.User.Identity?.IsAuthenticated != true) return Results.Challenge();
        if (!request.HttpContext.User.IsInRole(role)) return Results.Forbid();
        if (request.HttpContext.User.HasClaim("pwd_change", "true")) return Results.Forbid();
        return await ServiceSessionValidation.IsActiveAsync(request, clients) ? null : Results.Challenge();
    }

    public static long AccountId(HttpRequest request) =>
        long.TryParse(request.HttpContext.User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id) ? id : 0;
}
