using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Bus.Api;

public static class AuditCapture
{
    public static void Use(WebApplication app, string source)
    {
        if (source == "audit" || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AUDIT_SERVICE_URL"))) return;
        app.Use(async (context, next) =>
        {
            await next(context);
            if (context.Request.Path.StartsWithSegments("/internal") ||
                context.Request.Path.StartsWithSegments("/health") ||
                context.Request.Path.StartsWithSegments("/hubs") ||
                context.Request.Path.StartsWithSegments("/sandbox") ||
                context.Request.Path.StartsWithSegments("/api/tracking") ||
                context.Request.Path.StartsWithSegments("/admin/audit")) return;
            var anonymousLoginFailure = source == "auth" && string.Equals(context.Request.Path.Value, "/auth/login", StringComparison.OrdinalIgnoreCase)
                && context.Request.Method == "POST" && context.Response.StatusCode == 401;
            if (!anonymousLoginFailure && context.User.Identity?.IsAuthenticated != true) return;
            var actorText = context.User.FindFirstValue(JwtRegisteredClaimNames.Sub);
            var role = context.User.FindFirstValue("role");
            var actorId = 0L;
            if (anonymousLoginFailure) role = "ANONYMOUS";
            else if (!long.TryParse(actorText, NumberStyles.None, CultureInfo.InvariantCulture, out actorId) ||
                actorId < 1 || role is not ("ADMIN" or "USER" or "DRIVER" or "EMPLOYEE")) return;
            var template = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
            if (string.IsNullOrWhiteSpace(template) || template.Length > 200) return;
            if (!template.StartsWith('/')) template = "/" + template;
            var correlation = Guid.TryParse(context.Request.Headers["x-correlation-id"], out var valid)
                ? valid : Guid.NewGuid();
            long? target = null;
            foreach (var value in context.Request.RouteValues.Values)
                if (long.TryParse(value?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0)
                { target = number; break; }
            try
            {
                var db = context.RequestServices.GetRequiredService<NpgsqlDataSource>();
                await using var connection = await db.OpenConnectionAsync();
                await using var transaction = await connection.BeginTransactionAsync();
                await OutboxInfrastructure.EnqueueAsync(connection, transaction, source, "audit.activity", actorId,
                    new { actor_id = actorId, actor_role = role, action = context.Request.Method,
                        resource = template, target_id = target, status_code = context.Response.StatusCode,
                        correlation_id = correlation });
                await transaction.CommitAsync();
            }
            catch (Exception error)
            {
                context.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("AuditCapture").LogWarning(error, "Could not queue audit event");
            }
        });
    }
}
