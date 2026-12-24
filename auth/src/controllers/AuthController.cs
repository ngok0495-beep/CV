using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Auth.Models;
using Bus.Api;
using Auth;
using Microsoft.AspNetCore.RateLimiting;

namespace Auth.Controllers;

[ApiController]
[Route("auth")]
public sealed class AuthController(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, IConfiguration config, IHttpClientFactory clients, ApplicationDbContext db, AuthSessions sessions, AuthEmailTokens emailTokens) : ControllerBase
{
    public sealed record RegisterRequest(string? Email, string? Phone, string? Password, string? Full_Name);
    public sealed record LoginRequest(string? Email, string? Password);
    public sealed record RefreshRequest([property: JsonPropertyName("refresh_token")] string? RefreshToken);
    public sealed record ChangePasswordRequest([property: JsonPropertyName("current_password")] string? CurrentPassword, [property: JsonPropertyName("new_password")] string? NewPassword);
    public sealed record ForgotPasswordRequest(string? Email);
    public sealed record TokenRequest(string? Token);
    public sealed record ResetPasswordRequest(string? Token, [property: JsonPropertyName("new_password")] string? NewPassword);

    [HttpPost("register")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Register([FromBody] RegisterRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.Email) || string.IsNullOrWhiteSpace(input.Full_Name) || string.IsNullOrWhiteSpace(input.Password))
            return BadRequest(new { error = "Email, full_name, and password are required" });
        var phone = string.IsNullOrWhiteSpace(input.Phone) ? null : input.Phone.Trim();
        if (input.Email.Trim().Length > 320 || input.Full_Name.Trim().Length > 200 || phone?.Length > 30)
            return BadRequest(new { error = "Email, full_name, or phone is too long" });
        var email = input.Email.Trim().ToLowerInvariant();
        var user = await users.FindByEmailAsync(email);
        var created = user is null;
        if (!created) return Conflict(new { error = "Account already exists" });
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (created)
        {
            user = new ApplicationUser { UserName = email, Email = email, Role = "USER" };
            IdentityResult result;
            try { result = await users.CreateAsync(user, input.Password); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: "23505" })
            {
                return Conflict(new { error = "Account already exists" });
            }
            if (!result.Succeeded)
            {
                if (result.Errors.Any(error => error.Code is "DuplicateEmail" or "DuplicateUserName"))
                    return Conflict(new { error = "Account already exists" });
                return BadRequest(new { error = "Registration failed", details = result.Errors.Select(error => error.Description) });
            }
            if (!(await users.AddToRoleAsync(user, "USER")).Succeeded)
                throw new InvalidOperationException("User role assignment failed");
        }
        await OutboxInfrastructure.EnqueueAsync(
            (NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)transaction.GetDbTransaction(),
            "auth", "account.registered", user!.Id,
            new { email = user.Email, phone, full_name = input.Full_Name.Trim(), role = user.Role });
        await transaction.CommitAsync();
        await emailTokens.SendAsync(user!, "verify");
        try
        {
            var client = clients.CreateClient("user");
            using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/users")
            {
                Content = JsonContent.Create(new { id = user!.Id, email = user.Email, phone, full_name = input.Full_Name.Trim(), role = user.Role })
            };
            request.Headers.Add("x-api-key", config["INTERNAL_API_KEY"]);
            using var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
                    return Conflict(new { error = "User profile already exists with different data" });
                return StatusCode(202, new { id = user.Id, status = "pending_profile" });
            }
        }
        catch (HttpRequestException)
        {
            return StatusCode(202, new { id = user.Id, status = "pending_profile" });
        }
        catch (TaskCanceledException)
        {
            return StatusCode(202, new { id = user.Id, status = "pending_profile" });
        }
        var profile = new { id = user!.Id, email = user.Email, phone, full_name = input.Full_Name.Trim(), role = user.Role, created_at = user.CreatedAt };
        return StatusCode(created ? 201 : 200, profile);
    }

    [HttpPost("login")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login([FromBody] LoginRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.Email) || string.IsNullOrEmpty(input.Password))
            return BadRequest(new { error = "Email and password required" });
        var user = await users.FindByEmailAsync(input.Email.Trim());
        if (user is null || !user.IsActive || !(await signIn.CheckPasswordSignInAsync(user, input.Password, lockoutOnFailure: true)).Succeeded)
            return Unauthorized(new { error = "Invalid credentials" });
        if (user.Role == "USER") try
        {
            var client = clients.CreateClient("user");
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/users/{user.Id}");
            request.Headers.Add("x-api-key", config["INTERNAL_API_KEY"]);
            using var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                return StatusCode(503, new { error = "User profile is unavailable; retry registration if this is a new account" });
            var profile = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (profile.ValueKind != JsonValueKind.Object || !profile.TryGetProperty("email", out var profileEmail) || profileEmail.ValueKind != JsonValueKind.String || !string.Equals(profileEmail.GetString(), user.Email, StringComparison.OrdinalIgnoreCase))
                return StatusCode(503, new { error = "User profile does not match this account" });
        }
        catch (HttpRequestException)
        {
            return StatusCode(503, new { error = "User profile service is unavailable" });
        }
        catch (TaskCanceledException)
        {
            return StatusCode(503, new { error = "User profile service timed out" });
        }
        catch (JsonException)
        {
            return StatusCode(503, new { error = "User profile service returned invalid data" });
        }
        return SessionResponse(await sessions.IssueAsync(user));
    }

    [HttpPost("refresh")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Refresh([FromBody] RefreshRequest? input)
    {
        var refresh = ReadRefresh(input);
        if (string.IsNullOrWhiteSpace(refresh)) return Unauthorized(new { error = "Invalid refresh token" });
        var rotated = await sessions.RotateAsync(refresh);
        if (rotated is null) return Unauthorized(new { error = "Invalid refresh token" });
        var user = await users.FindByIdAsync(rotated.UserId.ToString());
        if (user is null || !user.IsActive) return Unauthorized(new { error = "Invalid refresh token" });
        return SessionResponse(new IssuedSession(sessions.CreateAccess(user, rotated.FamilyId, rotated.ExpiresAt), rotated.RefreshToken,
            Math.Max(1, (int)Math.Ceiling((rotated.ExpiresAt - DateTime.UtcNow).TotalSeconds))));
    }

    [HttpPost("forgot-password")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest input)
    {
        if (!string.IsNullOrWhiteSpace(input.Email))
        {
            var account = await users.FindByEmailAsync(input.Email.Trim());
            if (account is { IsActive: true }) await emailTokens.SendAsync(account, "reset");
        }
        return Accepted(new { status = "If the account exists, a reset email will be sent" });
    }

    [HttpPost("verify-email")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> VerifyEmail([FromBody] TokenRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.Token)) return BadRequest(new { error = "Invalid token" });
        var accepted = await AuthEmailTokens.ConsumeAsync(db, input.Token, "verify", async id =>
        {
            var account = await users.FindByIdAsync(id.ToString());
            if (account is null || !account.IsActive) return false;
            account.EmailConfirmed = true;
            return (await users.UpdateAsync(account)).Succeeded;
        });
        return accepted ? NoContent() : BadRequest(new { error = "Invalid or expired token" });
    }

    [Authorize]
    [HttpPost("send-verification")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> SendVerification()
    {
        if (!long.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id)) return Unauthorized();
        var account = await users.FindByIdAsync(id.ToString());
        if (account is null || !account.IsActive || !Guid.TryParse(User.FindFirstValue("sid"), out var family)
            || !await sessions.IsFamilyActiveAsync(id, family)) return Unauthorized();
        if (!account.EmailConfirmed) await emailTokens.SendAsync(account, "verify");
        return Accepted();
    }

    [HttpPost("reset-password")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.Token) || string.IsNullOrWhiteSpace(input.NewPassword))
            return BadRequest(new { error = "Invalid token or password" });
        long targetId = 0;
        var accepted = await AuthEmailTokens.ConsumeAsync(db, input.Token, "reset", async id =>
        {
            var account = await users.FindByIdAsync(id.ToString());
            if (account is null || !account.IsActive) return false;
            var identityToken = await users.GeneratePasswordResetTokenAsync(account);
            var result = await users.ResetPasswordAsync(account, identityToken, input.NewPassword);
            if (!result.Succeeded) return false;
            targetId = id;
            return true;
        });
        if (!accepted) return BadRequest(new { error = "Invalid token or password" });
        await sessions.RevokeAllAsync(targetId);
        return NoContent();
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] RefreshRequest? input)
    {
        var refresh = ReadRefresh(input);
        if (!string.IsNullOrWhiteSpace(refresh)) await sessions.RevokeAsync(refresh);
        Response.Cookies.Delete("__Host-bus-refresh", new CookieOptions { Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict });
        Response.Headers.CacheControl = "no-store";
        return NoContent();
    }

    [Authorize]
    [HttpPost("logout-all")]
    public async Task<IActionResult> LogoutAll()
    {
        if (!long.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id)) return Unauthorized();
        await sessions.RevokeAllAsync(id);
        Response.Cookies.Delete("__Host-bus-refresh", new CookieOptions { Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict });
        Response.Headers.CacheControl = "no-store";
        return NoContent();
    }

    [Authorize]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest input)
    {
        if (!long.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id)) return Unauthorized();
        var account = await users.FindByIdAsync(id.ToString());
        if (account is null || !account.IsActive || !Guid.TryParse(User.FindFirstValue("sid"), out var family)
            || !await sessions.IsFamilyActiveAsync(id, family)) return Unauthorized();
        if (string.IsNullOrEmpty(input.CurrentPassword) || string.IsNullOrEmpty(input.NewPassword)) return BadRequest();
        var result = await users.ChangePasswordAsync(account, input.CurrentPassword, input.NewPassword);
        if (!result.Succeeded) return BadRequest(new { error = "Password change failed", codes = result.Errors.Select(e => e.Code) });
        account.MustChangePassword = false;
        await users.UpdateAsync(account);
        await sessions.RevokeAllAsync(id);
        Response.Cookies.Delete("__Host-bus-refresh", new CookieOptions { Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict });
        return NoContent();
    }

    private string? ReadRefresh(RefreshRequest? input) => input?.RefreshToken ?? Request.Cookies["__Host-bus-refresh"];

    private IActionResult SessionResponse(IssuedSession issued)
    {
        Response.Headers.CacheControl = "no-store";
        if (Request.IsHttps)
        {
            Response.Cookies.Append("__Host-bus-refresh", issued.RefreshToken, new CookieOptions
            {
                HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict,
                Path = "/", Expires = DateTimeOffset.UtcNow.AddSeconds(issued.ExpiresIn)
            });
            return Ok(new { token = issued.AccessToken, token_type = "Bearer", expires_in = issued.ExpiresIn });
        }
        return Ok(new { token = issued.AccessToken, refresh_token = issued.RefreshToken, token_type = "Bearer", expires_in = issued.ExpiresIn });
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me()
    {
        var id = User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        if (string.IsNullOrEmpty(id)) return Unauthorized(new { error = "Invalid token" });
        var user = await users.FindByIdAsync(id);
        if (user is null || !user.IsActive) return Unauthorized(new { error = "Account is unavailable" });
        if (!Guid.TryParse(User.FindFirstValue("sid"), out var family) || !await sessions.IsFamilyActiveAsync(user.Id, family))
            return Unauthorized(new { error = "Session is revoked" });
        return Ok(new { id = user.Id, email = user.Email, role = user.Role, email_confirmed = user.EmailConfirmed, must_change_password = user.MustChangePassword });
    }
}
