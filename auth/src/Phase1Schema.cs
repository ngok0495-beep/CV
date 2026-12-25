using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Auth.Models;

namespace Auth;

public static class Phase1Schema
{
    public static async Task ApplyAsync(ApplicationDbContext db, RoleManager<IdentityRole<long>> roles)
    {
        await using var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using var command = new NpgsqlCommand("""
                CREATE TABLE IF NOT EXISTS auth_schema_versions (
                    version INTEGER PRIMARY KEY, applied_at TIMESTAMPTZ NOT NULL DEFAULT now()
                );
                ALTER TABLE "AspNetUsers" ADD COLUMN IF NOT EXISTS "IsActive" BOOLEAN NOT NULL DEFAULT true;
                ALTER TABLE "AspNetUsers" ADD COLUMN IF NOT EXISTS "MustChangePassword" BOOLEAN NOT NULL DEFAULT false;
                UPDATE "AspNetUsers" SET "Role" = 'USER' WHERE "Role" = 'CUSTOMER';
                UPDATE "AspNetUsers" SET "IsActive" = false WHERE "Role" = 'OPERATOR';
                DO $$ BEGIN
                    IF to_regclass('public.outbox_events') IS NOT NULL THEN
                        UPDATE outbox_events SET payload = jsonb_set(payload, '{role}', '"USER"'::jsonb)
                        WHERE event_type = 'account.registered' AND payload->>'role' = 'CUSTOMER';
                    END IF;
                END $$;
                CREATE TABLE IF NOT EXISTS refresh_sessions (
                    id UUID PRIMARY KEY, family_id UUID NOT NULL, user_id BIGINT NOT NULL REFERENCES "AspNetUsers"("Id"),
                    token_hash CHAR(64) NOT NULL UNIQUE, expires_at TIMESTAMPTZ NOT NULL,
                    used_at TIMESTAMPTZ, revoked_at TIMESTAMPTZ, created_at TIMESTAMPTZ NOT NULL DEFAULT now()
                );
                CREATE INDEX IF NOT EXISTS refresh_sessions_user_idx ON refresh_sessions(user_id, family_id);
                CREATE TABLE IF NOT EXISTS email_tokens (
                    id UUID PRIMARY KEY, user_id BIGINT NOT NULL REFERENCES "AspNetUsers"("Id"),
                    purpose VARCHAR(30) NOT NULL, token_hash CHAR(64) NOT NULL UNIQUE,
                    expires_at TIMESTAMPTZ NOT NULL, used_at TIMESTAMPTZ,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
                );
                ALTER TABLE email_tokens ADD COLUMN IF NOT EXISTS pending_email VARCHAR(320);
                CREATE TABLE IF NOT EXISTS auth_security_events (
                    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY, actor_id BIGINT,
                    action VARCHAR(80) NOT NULL, target_id BIGINT, correlation_id VARCHAR(100),
                    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
                );
                INSERT INTO auth_schema_versions(version) VALUES (1) ON CONFLICT DO NOTHING;
                """, connection, transaction);
            await command.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
        }
        await connection.CloseAsync();

        foreach (var name in new[] { "ADMIN", "USER", "DRIVER", "EMPLOYEE" })
            if (!await roles.RoleExistsAsync(name))
            {
                var result = await roles.CreateAsync(new IdentityRole<long>(name));
                if (!result.Succeeded) throw new InvalidOperationException($"Could not seed role {name}");
            }

        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "AspNetUserRoles" ("UserId", "RoleId")
            SELECT u."Id", r."Id" FROM "AspNetUsers" u JOIN "AspNetRoles" r ON r."NormalizedName" = u."Role"
            WHERE u."Role" IN ('ADMIN','USER','DRIVER','EMPLOYEE')
            ON CONFLICT DO NOTHING;
            """);
    }

    public static async Task SeedAdminAsync(UserManager<ApplicationUser> users, ApplicationDbContext db)
    {
        var email = Environment.GetEnvironmentVariable("ADMIN_SEED_EMAIL")?.Trim().ToLowerInvariant();
        var password = Environment.GetEnvironmentVariable("ADMIN_SEED_PASSWORD");
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("ADMIN_SEED_EMAIL and ADMIN_SEED_PASSWORD are required for --seed-admin");
        var existing = await users.FindByEmailAsync(email);
        if (existing is not null)
        {
            if (existing.Role != "ADMIN") throw new InvalidOperationException("Seed email already belongs to another account");
            return;
        }
        var admin = new ApplicationUser { UserName = email, Email = email, Role = "ADMIN", EmailConfirmed = true };
        var result = await users.CreateAsync(admin, password);
        if (!result.Succeeded) throw new InvalidOperationException("Admin seed failed: " + string.Join(", ", result.Errors.Select(e => e.Code)));
        await users.AddToRoleAsync(admin, "ADMIN");
        const string action = "admin.seeded";
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO auth_security_events(actor_id, action, target_id) VALUES ({admin.Id}, {action}, {admin.Id})");
    }
}
