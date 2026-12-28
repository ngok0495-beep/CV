using System.Text.Json;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using NpgsqlTypes;

namespace Bus.Api;

public sealed record ReferenceRule(string Field, string Source, string Resource);
public sealed record ResourceDefinition(string Table, string[] Fields, string[] Required, bool ReadOnly = false, bool AllowBearerRead = false, ReferenceRule[]? References = null, bool PublishEvent = false);

public static class ApiHost
{
    public static WebApplication Create(string[] args, string service, bool enableBearer = false,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        var connectionString = Environment.GetEnvironmentVariable("DATABASE_URL") ?? throw new InvalidOperationException("DATABASE_URL is required");
        var apiKey = Environment.GetEnvironmentVariable("INTERNAL_API_KEY") ?? throw new InvalidOperationException("INTERNAL_API_KEY is required");
        if (string.IsNullOrWhiteSpace(apiKey)) throw new InvalidOperationException("INTERNAL_API_KEY is required");
        builder.WebHost.UseUrls($"http://0.0.0.0:{Environment.GetEnvironmentVariable("PORT") ?? "3000"}");
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 64 * 1024);
        configureBuilder?.Invoke(builder);
        OutboxInfrastructure.AddServices(builder.Services, service, connectionString);
        if (enableBearer)
        {
            var jwtSecret = Environment.GetEnvironmentVariable("JWT_SECRET") ?? throw new InvalidOperationException("JWT_SECRET is required");
            if (Encoding.UTF8.GetByteCount(jwtSecret) < 32) throw new InvalidOperationException("JWT_SECRET must be at least 32 bytes");
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
            {
                options.Events = new JwtBearerEvents { OnMessageReceived = context =>
                {
                    if (context.Request.Path.StartsWithSegments("/hubs/tracking") && context.Request.Query.TryGetValue("access_token", out var token))
                        context.Token = token;
                    return Task.CompletedTask;
                }};
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = Environment.GetEnvironmentVariable("JWT_ISSUER") ?? "bus-auth",
                    ValidateAudience = true,
                    ValidAudience = Environment.GetEnvironmentVariable("JWT_AUDIENCE") ?? "bus-api",
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
                    NameClaimType = JwtRegisteredClaimNames.Sub,
                    RoleClaimType = "role",
                    ClockSkew = TimeSpan.Zero
                };
            });
            builder.Services.AddAuthorization();
        }
        var app = builder.Build();
        CorrelationContext.Use(app);
        app.Use(async (context, next) =>
        {
            try { await next(context); }
            catch (SessionServiceUnavailableException)
            {
                context.Response.StatusCode = 503;
                await context.Response.WriteAsJsonAsync(new { error = "Authentication service unavailable" });
            }
            catch (PostgresException error) when (error.SqlState == "23505")
            {
                context.Response.StatusCode = 409;
                await context.Response.WriteAsJsonAsync(new { error = "Resource already exists" });
            }
            catch (PostgresException error) when (new[] { "23503", "23514", "23502", "22P02", "22007", "22008", "22003", "22001" }.Contains(error.SqlState))
            {
                context.Response.StatusCode = 400;
                await context.Response.WriteAsJsonAsync(new { error = "Database constraint failed" });
            }
            catch (JsonException)
            {
                context.Response.StatusCode = 400;
                await context.Response.WriteAsJsonAsync(new { error = "Invalid JSON" });
            }
        });
        app.MapGet("/health", async (NpgsqlDataSource db) =>
        {
            await using var command = db.CreateCommand("SELECT 1");
            await command.ExecuteScalarAsync();
            return Results.Ok(new { service, database = "ok" });
        });
        if (enableBearer)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }
        AuditCapture.Use(app, service);
        OutboxInfrastructure.MapInbox(app);
        app.MapGet("/internal/metrics/auth-session", (HttpRequest request) =>
            Authorized(request) ? Results.Ok(ServiceSessionValidation.CircuitSnapshot()) : Results.Unauthorized());
        app.MapGet("/internal/metrics/messaging", MessagingDiagnostics.SnapshotAsync);
        return app;
    }

    public static bool Authorized(HttpRequest request) => request.Headers["x-api-key"] == Environment.GetEnvironmentVariable("INTERNAL_API_KEY");

    public static void MapResource(WebApplication app, ResourceDefinition resource)
    {
        var table = resource.Table;
        var outbox = app.Services.GetRequiredService<OutboxSettings>();
        app.MapGet($"/{table}", async Task<IResult> (HttpRequest request, NpgsqlDataSource db) =>
        {
            if (!Authorized(request) && !(resource.AllowBearerRead && request.HttpContext.User.Identity?.IsAuthenticated == true))
                return resource.AllowBearerRead ? Results.Challenge() : Results.Json(new { error = "Invalid API key" }, statusCode: 401);
            if (!TryPage(request, out var limit, out var offset)) return Results.BadRequest(new { error = "Invalid pagination" });
            await using var command = db.CreateCommand($"SELECT * FROM {table} ORDER BY id DESC LIMIT @limit OFFSET @offset");
            command.Parameters.AddWithValue("limit", limit);
            command.Parameters.AddWithValue("offset", offset);
            return Results.Ok(await ReadRows(command));
        });
        app.MapGet($"/{table}/{{id}}", async Task<IResult> (HttpRequest request, string id, NpgsqlDataSource db) =>
        {
            if (!Authorized(request) && !(resource.AllowBearerRead && request.HttpContext.User.Identity?.IsAuthenticated == true))
                return resource.AllowBearerRead ? Results.Challenge() : Results.Json(new { error = "Invalid API key" }, statusCode: 401);
            if (!long.TryParse(id, out var parsedId) || parsedId < 1) return Results.BadRequest(new { error = "Invalid id" });
            await using var command = db.CreateCommand($"SELECT * FROM {table} WHERE id = @id");
            command.Parameters.AddWithValue("id", parsedId);
            var rows = await ReadRows(command);
            return rows.Count == 0 ? Results.NotFound(new { error = "Not found" }) : Results.Ok(rows[0]);
        });
        if (resource.ReadOnly) return;

        app.MapPost($"/{table}", async Task<IResult> (HttpRequest request, NpgsqlDataSource db) =>
        {
            if (!Authorized(request)) return Results.Json(new { error = "Invalid API key" }, statusCode: 401);
            var (fields, error) = await ReadBody(request, resource, true);
            if (error is not null) return Results.BadRequest(new { error });
            await using var connection = await db.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            var referenceError = await ValidateReferencesAsync(connection, transaction, fields!, resource);
            if (referenceError is not null) return Results.Conflict(new { error = referenceError });
            await using var command = new NpgsqlCommand($"INSERT INTO {table} ({string.Join(", ", fields!.Keys)}) VALUES ({string.Join(", ", fields.Keys.Select((_, i) => $"@p{i}"))}) RETURNING *", connection, transaction);
            AddValues(command, fields);
            var rows = await ReadRows(command);
            if (resource.PublishEvent)
                await OutboxInfrastructure.EnqueueAsync(connection, transaction, outbox.Source, $"{table}.upserted", long.Parse(rows[0]["id"]!.ToString()!), rows[0]);
            await transaction.CommitAsync();
            return Results.Created($"/{table}/{rows[0]["id"]}", rows[0]);
        });
        app.MapPatch($"/{table}/{{id}}", async Task<IResult> (HttpRequest request, string id, NpgsqlDataSource db) =>
        {
            if (!Authorized(request)) return Results.Json(new { error = "Invalid API key" }, statusCode: 401);
            if (!long.TryParse(id, out var parsedId) || parsedId < 1) return Results.BadRequest(new { error = "Invalid id" });
            var (fields, error) = await ReadBody(request, resource, false);
            if (error is not null) return Results.BadRequest(new { error });
            await using var connection = await db.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            var referenceError = await ValidateReferencesAsync(connection, transaction, fields!, resource);
            if (referenceError is not null) return Results.Conflict(new { error = referenceError });
            await using var command = new NpgsqlCommand($"UPDATE {table} SET {string.Join(", ", fields!.Keys.Select((name, i) => $"{name} = @p{i}"))} WHERE id = @id RETURNING *", connection, transaction);
            AddValues(command, fields);
            command.Parameters.AddWithValue("id", parsedId);
            var rows = await ReadRows(command);
            if (rows.Count == 0) return Results.NotFound(new { error = "Not found" });
            if (resource.PublishEvent)
                await OutboxInfrastructure.EnqueueAsync(connection, transaction, outbox.Source, $"{table}.upserted", parsedId, rows[0]);
            await transaction.CommitAsync();
            return Results.Ok(rows[0]);
        });
    }

    public static async Task<List<Dictionary<string, object?>>> ReadRows(NpgsqlCommand command)
    {
        var rows = new List<Dictionary<string, object?>>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                if (await reader.IsDBNullAsync(i)) { row[reader.GetName(i)] = null; continue; }
                var value = reader.GetValue(i);
                row[reader.GetName(i)] = value switch
                {
                    long number => number.ToString(CultureInfo.InvariantCulture),
                    decimal number => number.ToString(CultureInfo.InvariantCulture),
                    _ => value
                };
            }
            rows.Add(row);
        }
        return rows;
    }

    public static void AddValues(NpgsqlCommand command, IReadOnlyDictionary<string, JsonElement> fields)
    {
        var i = 0;
        foreach (var value in fields.Values)
        {
            var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
            command.Parameters.Add(new NpgsqlParameter($"p{i++}", NpgsqlDbType.Unknown) { Value = value.ValueKind == JsonValueKind.Null ? DBNull.Value : text! });
        }
    }

    private static async Task<string?> ValidateReferencesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        IReadOnlyDictionary<string, JsonElement> fields, ResourceDefinition resource)
    {
        foreach (var rule in resource.References ?? [])
        {
            if (!fields.TryGetValue(rule.Field, out var value) || value.ValueKind == JsonValueKind.Null) continue;
            var raw = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
            if (!long.TryParse(raw, out var id) || id < 1) return $"Invalid {rule.Field}";
            await using var command = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM service_refs WHERE source = @source AND resource = @resource AND id = @id)", connection, transaction);
            command.Parameters.AddWithValue("source", rule.Source);
            command.Parameters.AddWithValue("resource", rule.Resource);
            command.Parameters.AddWithValue("id", id);
            if (await command.ExecuteScalarAsync() is not true)
                return $"{rule.Field} is not synchronized from {rule.Source} yet";
        }
        return null;
    }

    private static bool TryPage(HttpRequest request, out int limit, out int offset)
    {
        limit = 50;
        offset = 0;
        if (request.Query.TryGetValue("limit", out var rawLimit) && (!int.TryParse(rawLimit, out limit) || limit < 1)) return false;
        if (request.Query.TryGetValue("offset", out var rawOffset) && (!int.TryParse(rawOffset, out offset) || offset < 0)) return false;
        limit = Math.Min(limit, 100);
        return true;
    }

    private static async Task<(Dictionary<string, JsonElement>?, string?)> ReadBody(HttpRequest request, ResourceDefinition resource, bool creating)
    {
        if (!request.HasJsonContentType()) return (null, "Content-Type must be application/json");
        var body = await request.ReadFromJsonAsync<JsonElement>();
        if (body.ValueKind != JsonValueKind.Object) return (null, "JSON object required");
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var item in body.EnumerateObject())
            if (!fields.TryAdd(item.Name, item.Value)) return (null, $"Duplicate field: {item.Name}");
        if (fields.Count == 0) return (null, "At least one field is required");
        var unknown = fields.Keys.Where(key => !resource.Fields.Contains(key)).ToArray();
        if (unknown.Length != 0) return (null, $"Unknown fields: {string.Join(", ", unknown)}");
        if (fields.Values.Any(value => value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)) return (null, "Scalar values are required");
        if (creating)
        {
            var missing = resource.Required.Where(key => !fields.TryGetValue(key, out var value) || value.ValueKind == JsonValueKind.Null || (value.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(value.GetString()))).ToArray();
            if (missing.Length != 0) return (null, $"Missing fields: {string.Join(", ", missing)}");
        }
        return (fields, null);
    }
}
