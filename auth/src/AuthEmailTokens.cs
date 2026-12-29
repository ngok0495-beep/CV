using System.Security.Cryptography;
using System.Text;
using Auth.Models;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Auth;

public sealed class AuthEmailTokens(NpgsqlDataSource dataSource, IConfiguration config, ILogger<AuthEmailTokens> logger)
{
    public async Task SendAsync(ApplicationUser user, string purpose, string? recipient = null)
    {
        if (purpose is not ("verify" or "reset" or "change_email")) throw new ArgumentOutOfRangeException(nameof(purpose));
        if (purpose == "change_email" && string.IsNullOrWhiteSpace(recipient)) throw new ArgumentException("New email required", nameof(recipient));
        var token = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(48));
        await using (var command = dataSource.CreateCommand("""
            INSERT INTO email_tokens(id, user_id, purpose, token_hash, expires_at, pending_email)
            VALUES (@id, @user, @purpose, @hash, now() + @lifetime, @pending)
            """))
        {
            command.Parameters.AddWithValue("id", Guid.NewGuid());
            command.Parameters.AddWithValue("user", user.Id);
            command.Parameters.AddWithValue("purpose", purpose);
            command.Parameters.AddWithValue("hash", AuthSessions.Hash(token));
            command.Parameters.AddWithValue("lifetime", purpose == "verify" ? TimeSpan.FromHours(24) : TimeSpan.FromMinutes(30));
            command.Parameters.Add(new NpgsqlParameter("pending", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = (object?)recipient ?? DBNull.Value });
            await command.ExecuteNonQueryAsync();
        }
        var host = config["SMTP_HOST"];
        var from = config["SMTP_FROM"];
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from))
        {
            logger.LogWarning("Email delivery is not configured for {Purpose}", purpose);
            return;
        }
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(from));
        message.To.Add(MailboxAddress.Parse(recipient ?? user.Email!));
        message.Subject = purpose switch { "verify" => "Verify your BusBooking email", "change_email" => "Confirm your new BusBooking email", _ => "Reset your BusBooking password" };
        message.Body = new TextPart("plain")
        {
            Text = purpose switch
            {
                "verify" => $"Your one-time email verification token (valid for 24 hours): {token}",
                "change_email" => $"Your one-time email change token (valid for 30 minutes): {token}",
                _ => $"Your one-time password reset token (valid for 30 minutes): {token}"
            }
        };
        try
        {
            using var smtp = new MailKit.Net.Smtp.SmtpClient();
            await smtp.ConnectAsync(host, int.TryParse(config["SMTP_PORT"], out var port) ? port : 587, SecureSocketOptions.Auto);
            if (!string.IsNullOrWhiteSpace(config["SMTP_USER"]))
                await smtp.AuthenticateAsync(config["SMTP_USER"]!, config["SMTP_PASSWORD"] ?? string.Empty);
            await smtp.SendAsync(message);
            await smtp.DisconnectAsync(true);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Email delivery failed for {Purpose}", purpose);
        }
    }

    public static async Task<bool> ConsumeAsync(ApplicationDbContext db, string token, string purpose, Func<long, Task<bool>> apply)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using var command = new NpgsqlCommand("""
            UPDATE email_tokens SET used_at = now()
            WHERE token_hash = @hash AND purpose = @purpose AND used_at IS NULL AND expires_at > now()
            RETURNING user_id
            """, connection, (NpgsqlTransaction)transaction.GetDbTransaction());
        command.Parameters.AddWithValue("hash", AuthSessions.Hash(token));
        command.Parameters.AddWithValue("purpose", purpose);
        var id = await command.ExecuteScalarAsync();
        if (id is null) return false;
        if (!await apply((long)id)) return false;
        if (purpose == "reset")
        {
            await using var invalidate = new NpgsqlCommand("""
                UPDATE email_tokens SET used_at=now()
                WHERE user_id=@user AND purpose='reset' AND used_at IS NULL
                """, connection, (NpgsqlTransaction)transaction.GetDbTransaction());
            invalidate.Parameters.AddWithValue("user", (long)id);
            await invalidate.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
        return true;
    }

    public static async Task InvalidateResetsAsync(ApplicationDbContext db, long userId)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE email_tokens SET used_at=now()
            WHERE user_id={userId} AND purpose='reset' AND used_at IS NULL
            """);
    }
}
