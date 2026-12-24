using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Bus.Api;
using Auth;
using Auth.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Auth.Controllers;

[ApiController]
[Route("admin/accounts")]
[Authorize(Roles = "ADMIN")]
public sealed class AdminAccountsController(UserManager<ApplicationUser> users, ApplicationDbContext db, AuthSessions sessions) : ControllerBase
{
    public sealed record CreateAccountRequest(string? Email, [property: JsonPropertyName("temporary_password")] string? TemporaryPassword, string? Role);
    public sealed record StatusRequest([property: JsonPropertyName("is_active")] bool IsActive);

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateAccountRequest input)
    {
        var actor = await ActiveAdminAsync();
        if (actor is null) return Forbid();
        if (input.Role is not ("DRIVER" or "EMPLOYEE") || string.IsNullOrWhiteSpace(input.Email) || string.IsNullOrWhiteSpace(input.TemporaryPassword))
            return BadRequest(new { error = "Role, email and temporary password are required" });
        var email = input.Email.Trim().ToLowerInvariant();
        if (email.Length > 320 || !email.Contains('@')) return BadRequest(new { error = "Invalid email" });
        if (await users.FindByEmailAsync(email) is not null) return Conflict(new { error = "Account exists" });
        await using var transaction = await db.Database.BeginTransactionAsync();
        var account = new ApplicationUser
        {
            UserName = email, Email = email, Role = input.Role, EmailConfirmed = true,
            MustChangePassword = true
        };
        var result = await users.CreateAsync(account, input.TemporaryPassword);
        if (!result.Succeeded) return BadRequest(new { error = "Account creation failed", codes = result.Errors.Select(e => e.Code) });
        result = await users.AddToRoleAsync(account, input.Role);
        if (!result.Succeeded) throw new InvalidOperationException("Role assignment failed");
        const string action = "account.provisioned";
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO auth_security_events(actor_id, action, target_id, correlation_id) VALUES ({actor.Id}, {action}, {account.Id}, {HttpContext.TraceIdentifier})");
        await OutboxInfrastructure.EnqueueAsync((NpgsqlConnection)db.Database.GetDbConnection(),
            (NpgsqlTransaction)transaction.GetDbTransaction(), "auth", action, account.Id,
            new { email = account.Email, role = account.Role, is_active = true });
        await transaction.CommitAsync();
        return StatusCode(201, new { id = account.Id, email = account.Email, role = account.Role, must_change_password = true });
    }

    [HttpPatch("{id:long}/status")]
    public async Task<IActionResult> Status(long id, [FromBody] StatusRequest input)
    {
        var actor = await ActiveAdminAsync();
        if (actor is null) return Forbid();
        if (id == actor.Id && !input.IsActive) return BadRequest(new { error = "Cannot disable own admin account" });
        var target = await users.FindByIdAsync(id.ToString());
        if (target is null) return NotFound();
        if (target.Role is not ("ADMIN" or "USER" or "DRIVER" or "EMPLOYEE"))
            return BadRequest(new { error = "Legacy role requires manual reprovisioning" });
        await using var transaction = await db.Database.BeginTransactionAsync();
        target.IsActive = input.IsActive;
        var result = await users.UpdateAsync(target);
        if (!result.Succeeded) throw new InvalidOperationException("Account status update failed");
        var action = input.IsActive ? "account.enabled" : "account.disabled";
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO auth_security_events(actor_id, action, target_id, correlation_id) VALUES ({actor.Id}, {action}, {id}, {HttpContext.TraceIdentifier})");
        if (target.Role is "DRIVER" or "EMPLOYEE")
            await OutboxInfrastructure.EnqueueAsync((NpgsqlConnection)db.Database.GetDbConnection(),
                (NpgsqlTransaction)transaction.GetDbTransaction(), "auth", action, id,
                new { role = target.Role, is_active = input.IsActive });
        await transaction.CommitAsync();
        if (!input.IsActive) await sessions.RevokeAllAsync(id);
        return Ok(new { id, is_active = target.IsActive });
    }

    private async Task<ApplicationUser?> ActiveAdminAsync()
    {
        if (!long.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id)) return null;
        var actor = await users.FindByIdAsync(id.ToString());
        if (actor is null || !actor.IsActive || actor.Role != "ADMIN" || actor.MustChangePassword) return null;
        return Guid.TryParse(User.FindFirstValue("sid"), out var family) && await sessions.IsFamilyActiveAsync(id, family) ? actor : null;
    }
}
