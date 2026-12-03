using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Auth.Models;
using Bus.Api;

namespace Auth.Controllers;

[ApiController]
[Route("auth")]
public sealed class AuthController(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, IConfiguration config, IHttpClientFactory clients, ApplicationDbContext db) : ControllerBase
{
    public sealed record RegisterRequest(string? Email, string? Phone, string? Password, string? Full_Name);
    public sealed record LoginRequest(string? Email, string? Password);

    [HttpPost("register")]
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
        if (!created && !(await signIn.CheckPasswordSignInAsync(user!, input.Password, lockoutOnFailure: true)).Succeeded)
            return BadRequest(new { error = "Registration failed" });
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (created)
        {
            user = new ApplicationUser { UserName = email, Email = email };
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
        }
        await OutboxInfrastructure.EnqueueAsync(
            (NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)transaction.GetDbTransaction(),
            "auth", "account.registered", user!.Id,
            new { email = user.Email, phone, full_name = input.Full_Name.Trim(), role = user.Role });
        await transaction.CommitAsync();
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
    public async Task<IActionResult> Login([FromBody] LoginRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.Email) || string.IsNullOrEmpty(input.Password))
            return BadRequest(new { error = "Email and password required" });
        var user = await users.FindByEmailAsync(input.Email.Trim());
        if (user is null || !(await signIn.CheckPasswordSignInAsync(user, input.Password, lockoutOnFailure: true)).Succeeded)
            return Unauthorized(new { error = "Invalid credentials" });
        try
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
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["JWT_SECRET"]!));
        var token = new JwtSecurityToken(
            issuer: config["JWT_ISSUER"] ?? "bus-auth",
            audience: config["JWT_AUDIENCE"] ?? "bus-api",
            claims: [new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()), new Claim("role", user.Role)],
            expires: DateTime.UtcNow.AddHours(1), signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        Response.Headers.CacheControl = "no-store";
        return Ok(new { token = new JwtSecurityTokenHandler().WriteToken(token), token_type = "Bearer", expires_in = 3600 });
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me()
    {
        var id = User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        if (string.IsNullOrEmpty(id)) return Unauthorized(new { error = "Invalid token" });
        var user = await users.FindByIdAsync(id);
        return user is null ? Unauthorized(new { error = "Account no longer exists" })
            : Ok(new { id = user.Id, email = user.Email, role = user.Role });
    }
}
