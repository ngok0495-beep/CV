using Bus.Api;
using Npgsql;
using NpgsqlTypes;
using User.Models;
using System.Security.Claims;

var app = ApiHost.Create(args, "user", enableBearer: true, configureBuilder: builder =>
{
    var authUrl = Environment.GetEnvironmentVariable("AUTH_SERVICE_URL") ?? throw new InvalidOperationException("AUTH_SERVICE_URL is required");
    builder.Services.AddHttpClient("auth-session", client =>
    {
        client.BaseAddress = new Uri(authUrl);
        client.Timeout = TimeSpan.FromSeconds(3);
    });
});
await UserSchema.ApplyAsync(app.Services.GetRequiredService<NpgsqlDataSource>());

app.MapGet("/users/me", async Task<IResult> (HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients) =>
{
    if (!long.TryParse(request.HttpContext.User.FindFirstValue("sub"), out var id)) return Results.Challenge();
    if (!await ActiveSession(request, clients)) return Results.Challenge();
    await using var command = db.CreateCommand("SELECT id, email, phone, address, full_name, role, created_at FROM user_profiles WHERE id = @id AND role = 'USER'");
    command.Parameters.AddWithValue("id", id);
    var rows = await ApiHost.ReadRows(command);
    return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
});

app.MapPatch("/users/me", async Task<IResult> (HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients) =>
{
    if (!long.TryParse(request.HttpContext.User.FindFirstValue("sub"), out var id)) return Results.Challenge();
    if (!await ActiveSession(request, clients)) return Results.Challenge();
    if (!request.HasJsonContentType()) return Results.BadRequest(new { error = "JSON required" });
    var input = await request.ReadFromJsonAsync<UserProfileUpdateRequest>();
    if (input is null || string.IsNullOrWhiteSpace(input.FullName) || input.FullName.Trim().Length > 200 || input.Phone?.Trim().Length > 30 || input.Address?.Trim().Length > 300)
        return Results.BadRequest(new { error = "Invalid profile" });
    await using var connection = await db.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    await using var command = new NpgsqlCommand("""
        UPDATE user_profiles SET full_name = @name, phone = @phone, address = @address
        WHERE id = @id AND role = 'USER'
        RETURNING id, email, phone, address, full_name, role, created_at
        """, connection, transaction);
    command.Parameters.AddWithValue("id", id);
    command.Parameters.AddWithValue("name", input.FullName.Trim());
    command.Parameters.Add(new NpgsqlParameter("phone", NpgsqlDbType.Varchar) { Value = (object?)(string.IsNullOrWhiteSpace(input.Phone) ? null : input.Phone.Trim()) ?? DBNull.Value });
    command.Parameters.Add(new NpgsqlParameter("address", NpgsqlDbType.Varchar) { Value = (object?)(string.IsNullOrWhiteSpace(input.Address) ? null : input.Address.Trim()) ?? DBNull.Value });
    var rows = await ApiHost.ReadRows(command);
    if (rows.Count == 0) return Results.NotFound();
    await OutboxInfrastructure.EnqueueAsync(connection, transaction, "user", "user_profiles.upserted", id, new { id });
    await transaction.CommitAsync();
    return Results.Ok(rows[0]);
});

app.MapPatch("/internal/users/{id:long}/email", async Task<IResult> (long id, HttpRequest request, NpgsqlDataSource db) =>
{
    if (!ApiHost.Authorized(request)) return Results.Unauthorized();
    if (!request.HasJsonContentType()) return Results.BadRequest(new { error = "JSON required" });
    var input = await request.ReadFromJsonAsync<EmailSyncRequest>();
    if (id < 1 || string.IsNullOrWhiteSpace(input?.Email) || input.Email.Length > 320 || string.IsNullOrWhiteSpace(input.OldEmail))
        return Results.BadRequest(new { error = "Invalid email" });
    await using var command = db.CreateCommand("UPDATE user_profiles SET email = @email WHERE id = @id AND role = 'USER' AND (email = @old OR email = @email) RETURNING id");
    command.Parameters.AddWithValue("id", id);
    command.Parameters.AddWithValue("email", input.Email.Trim().ToLowerInvariant());
    command.Parameters.AddWithValue("old", input.OldEmail);
    try { return await command.ExecuteScalarAsync() is null ? Results.Conflict(new { error = "Email sync is out of date" }) : Results.NoContent(); }
    catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation)
    { return Results.Conflict(new { error = "Email is already in use" }); }
});

app.MapGet("/users", ListUsers);
app.MapGet("/admin/users", ListUsers);

async Task<IResult> ListUsers(HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients)
{
    if (!ApiHost.Authorized(request))
    {
        if (request.HttpContext.User.Identity?.IsAuthenticated != true) return Results.Challenge();
        if (!request.HttpContext.User.IsInRole("ADMIN")) return Results.Forbid();
        if (request.HttpContext.User.HasClaim("pwd_change", "true")) return Results.Forbid();
        if (!await ActiveSession(request, clients)) return Results.Challenge();
    }
    var limit = 50;
    var offset = 0;
    if (request.Query.TryGetValue("limit", out var rawLimit) && (!int.TryParse(rawLimit, out limit) || limit < 1)) return Results.BadRequest(new { error = "Invalid pagination" });
    if (request.Query.TryGetValue("offset", out var rawOffset) && (!int.TryParse(rawOffset, out offset) || offset < 0)) return Results.BadRequest(new { error = "Invalid pagination" });
    await using var command = db.CreateCommand("SELECT id, email, phone, full_name, role, created_at FROM user_profiles ORDER BY id DESC LIMIT @limit OFFSET @offset");
    command.Parameters.AddWithValue("limit", Math.Min(limit, 100));
    command.Parameters.AddWithValue("offset", offset);
    return Results.Ok(await ApiHost.ReadRows(command));
}

app.MapGet("/users/{id}", async Task<IResult> (HttpRequest request, string id, NpgsqlDataSource db, IHttpClientFactory clients) =>
{
    if (!long.TryParse(id, out var userId) || userId < 1) return Results.BadRequest(new { error = "Invalid id" });
    if (!ApiHost.Authorized(request))
    {
        if (request.HttpContext.User.Identity?.IsAuthenticated != true) return Results.Challenge();
        var ownProfile = long.TryParse(request.HttpContext.User.FindFirst("sub")?.Value, out var subjectId) && subjectId == userId;
        if (!request.HttpContext.User.IsInRole("ADMIN") && !ownProfile)
            return Results.Forbid();
        if (request.HttpContext.User.IsInRole("ADMIN") && request.HttpContext.User.HasClaim("pwd_change", "true")) return Results.Forbid();
        if (!await ActiveSession(request, clients)) return Results.Challenge();
    }
    await using var command = db.CreateCommand("SELECT id, email, phone, full_name, role, created_at FROM user_profiles WHERE id = @id");
    command.Parameters.AddWithValue("id", userId);
    var rows = await ApiHost.ReadRows(command);
    return rows.Count == 0 ? Results.NotFound(new { error = "Not found" }) : Results.Ok(rows[0]);
});

app.MapPost("/internal/users", async Task<IResult> (HttpRequest request, NpgsqlDataSource db) =>
{
    if (!ApiHost.Authorized(request)) return Results.Json(new { error = "Invalid API key" }, statusCode: 401);
    if (!request.HasJsonContentType()) return Results.BadRequest(new { error = "Content-Type must be application/json" });
    var profile = await request.ReadFromJsonAsync<UserProfileRequest>();
    if (profile is null || profile.Id < 1 || string.IsNullOrWhiteSpace(profile.Email) || profile.Email.Trim().Length > 320 || !profile.Email.Contains('@') || string.IsNullOrWhiteSpace(profile.FullName) || profile.FullName.Trim().Length > 200 || profile.Role != "USER" || profile.Phone?.Length > 30)
        return Results.BadRequest(new { error = "Invalid user profile" });
    var email = profile.Email.Trim().ToLowerInvariant();
    var phone = string.IsNullOrWhiteSpace(profile.Phone) ? null : profile.Phone.Trim();
    var fullName = profile.FullName.Trim();
    await using var connection = await db.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    await using var command = new NpgsqlCommand("INSERT INTO user_profiles (id, email, phone, full_name, role) VALUES (@id, @email, @phone, @name, @role) ON CONFLICT (id) DO NOTHING RETURNING id, email, phone, full_name, role, created_at", connection, transaction);
    command.Parameters.AddWithValue("id", profile.Id);
    command.Parameters.AddWithValue("email", email);
    command.Parameters.Add(new NpgsqlParameter("phone", NpgsqlDbType.Varchar) { Value = (object?)phone ?? DBNull.Value });
    command.Parameters.AddWithValue("name", fullName);
    command.Parameters.AddWithValue("role", profile.Role!);
    var rows = await ApiHost.ReadRows(command);
    if (rows.Count == 0)
    {
        await using var existing = new NpgsqlCommand("SELECT id, email, phone, full_name, role, created_at FROM user_profiles WHERE id = @id", connection, transaction);
        existing.Parameters.AddWithValue("id", profile.Id);
        rows = await ApiHost.ReadRows(existing);
        if (rows.Count == 0 || !string.Equals((string?)rows[0]["email"], email, StringComparison.OrdinalIgnoreCase)
            || !string.Equals((string?)rows[0]["phone"], phone, StringComparison.Ordinal)
            || !string.Equals((string?)rows[0]["full_name"], fullName, StringComparison.Ordinal)
            || !string.Equals((string?)rows[0]["role"], profile.Role, StringComparison.Ordinal))
            return Results.Conflict(new { error = "User profile already exists with different data" });
        return Results.Ok(rows[0]);
    }
    await OutboxInfrastructure.EnqueueAsync(connection, transaction, "user", "user_profiles.upserted", profile.Id, new { id = profile.Id });
    await transaction.CommitAsync();
    return Results.Created($"/users/{rows[0]["id"]}", rows[0]);
});

await OutboxInfrastructure.InitializeAsync(app);
app.Run();

async Task<bool> ActiveSession(HttpRequest request, IHttpClientFactory clients)
{
    return await ServiceSessionValidation.IsActiveAsync(request, clients);
}

public sealed record EmailSyncRequest(string? Email, [property: System.Text.Json.Serialization.JsonPropertyName("old_email")] string? OldEmail);
