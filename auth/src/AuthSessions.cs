using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Auth.Models;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Auth;

public sealed record IssuedSession(string AccessToken, string RefreshToken, int ExpiresIn);
public sealed record RotatedSession(long UserId, Guid FamilyId, string RefreshToken, DateTime ExpiresAt);

public sealed class AuthSessions(NpgsqlDataSource dataSource, IConfiguration config)
{
    public const int AccessSeconds = 3600;

    public async Task<IssuedSession> IssueAsync(ApplicationUser user)
    {
        var refresh = NewToken();
        var family = Guid.NewGuid();
        var expiresAt = DateTime.UtcNow.AddSeconds(AccessSeconds);
        await using var command = dataSource.CreateCommand("""
            INSERT INTO refresh_sessions(id, family_id, user_id, token_hash, expires_at)
            VALUES (@id, @family, @user, @hash, @expires)
            """);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("family", family);
        command.Parameters.AddWithValue("user", user.Id);
        command.Parameters.AddWithValue("hash", Hash(refresh));
        command.Parameters.AddWithValue("expires", expiresAt);
        await command.ExecuteNonQueryAsync();
        return new IssuedSession(CreateAccess(user, family, expiresAt), refresh, AccessSeconds);
    }

    public async Task<RotatedSession?> RotateAsync(string refresh)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var read = new NpgsqlCommand("""
            SELECT s.id, s.family_id, s.user_id, s.expires_at, s.used_at, s.revoked_at, u."IsActive",
                   (SELECT MIN(created_at) FROM refresh_sessions WHERE user_id = s.user_id AND family_id = s.family_id)
            FROM refresh_sessions s JOIN "AspNetUsers" u ON u."Id" = s.user_id
            WHERE s.token_hash = @hash FOR UPDATE OF s
            """, connection, transaction);
        read.Parameters.AddWithValue("hash", Hash(refresh));
        Guid id;
        Guid family;
        long userId;
        DateTime expires, familyCreated;
        bool used, revoked, active;
        await using (var reader = await read.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) return null;
            id = reader.GetGuid(0);
            family = reader.GetGuid(1);
            userId = reader.GetInt64(2);
            expires = reader.GetDateTime(3);
            used = !reader.IsDBNull(4);
            revoked = !reader.IsDBNull(5);
            active = reader.GetBoolean(6);
            familyCreated = reader.GetDateTime(7);
        }
        if (used)
        {
            await RevokeFamilyAsync(connection, transaction, family);
            await transaction.CommitAsync();
            return null;
        }
        expires = expires < familyCreated.AddSeconds(AccessSeconds) ? expires : familyCreated.AddSeconds(AccessSeconds);
        if (revoked || !active || expires <= DateTime.UtcNow) return null;
        var next = NewToken();
        await using (var update = new NpgsqlCommand("UPDATE refresh_sessions SET used_at = now() WHERE id = @id", connection, transaction))
        {
            update.Parameters.AddWithValue("id", id);
            await update.ExecuteNonQueryAsync();
        }
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO refresh_sessions(id, family_id, user_id, token_hash, expires_at)
            VALUES (@id, @family, @user, @hash, @expires)
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", Guid.NewGuid());
            insert.Parameters.AddWithValue("family", family);
            insert.Parameters.AddWithValue("user", userId);
            insert.Parameters.AddWithValue("hash", Hash(next));
            insert.Parameters.AddWithValue("expires", expires);
            await insert.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
        return new RotatedSession(userId, family, next, expires);
    }

    public async Task RevokeAsync(string refresh)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE refresh_sessions SET revoked_at = COALESCE(revoked_at, now())
            WHERE family_id = (SELECT family_id FROM refresh_sessions WHERE token_hash = @hash)
            """);
        command.Parameters.AddWithValue("hash", Hash(refresh));
        await command.ExecuteNonQueryAsync();
    }

    public async Task RevokeAllAsync(long userId)
    {
        await using var command = dataSource.CreateCommand("UPDATE refresh_sessions SET revoked_at = COALESCE(revoked_at, now()) WHERE user_id = @user");
        command.Parameters.AddWithValue("user", userId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<bool> IsFamilyActiveAsync(long userId, Guid family)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT EXISTS(SELECT 1 FROM refresh_sessions
            WHERE user_id = @user AND family_id = @family AND revoked_at IS NULL AND expires_at > now())
            AND (SELECT MIN(created_at) FROM refresh_sessions WHERE user_id = @user AND family_id = @family) > now() - interval '1 hour'
            """);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("family", family);
        return (bool)(await command.ExecuteScalarAsync() ?? false);
    }

    private static async Task RevokeFamilyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid family)
    {
        await using var revoke = new NpgsqlCommand("UPDATE refresh_sessions SET revoked_at = COALESCE(revoked_at, now()) WHERE family_id = @family", connection, transaction);
        revoke.Parameters.AddWithValue("family", family);
        await revoke.ExecuteNonQueryAsync();
    }

    public string CreateAccess(ApplicationUser user, Guid family, DateTime expiresAt)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["JWT_SECRET"]!));
        var jwt = new JwtSecurityToken(
            issuer: config["JWT_ISSUER"] ?? "bus-auth",
            audience: config["JWT_AUDIENCE"] ?? "bus-api",
            claims: [new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()), new Claim("role", user.Role), new Claim("sid", family.ToString()), new Claim("pwd_change", user.MustChangePassword ? "true" : "false"), new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())],
            expires: expiresAt,
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private static string NewToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(48));
    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}
