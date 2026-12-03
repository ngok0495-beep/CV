using Bus.Api;
using Npgsql;
using NpgsqlTypes;
using User.Models;

var app = ApiHost.Create(args, "user", enableBearer: true);

app.MapGet("/users", async Task<IResult> (HttpRequest request, NpgsqlDataSource db) =>
{
    if (!ApiHost.Authorized(request))
    {
        if (request.HttpContext.User.Identity?.IsAuthenticated != true) return Results.Challenge();
        if (!request.HttpContext.User.IsInRole("ADMIN")) return Results.Forbid();
    }
    var limit = 50;
    var offset = 0;
    if (request.Query.TryGetValue("limit", out var rawLimit) && (!int.TryParse(rawLimit, out limit) || limit < 1)) return Results.BadRequest(new { error = "Invalid pagination" });
    if (request.Query.TryGetValue("offset", out var rawOffset) && (!int.TryParse(rawOffset, out offset) || offset < 0)) return Results.BadRequest(new { error = "Invalid pagination" });
    await using var command = db.CreateCommand("SELECT id, email, phone, full_name, role, created_at FROM user_profiles ORDER BY id DESC LIMIT @limit OFFSET @offset");
    command.Parameters.AddWithValue("limit", Math.Min(limit, 100));
    command.Parameters.AddWithValue("offset", offset);
    return Results.Ok(await ApiHost.ReadRows(command));
});

app.MapGet("/users/{id}", async Task<IResult> (HttpRequest request, string id, NpgsqlDataSource db) =>
{
    if (!long.TryParse(id, out var userId) || userId < 1) return Results.BadRequest(new { error = "Invalid id" });
    if (!ApiHost.Authorized(request))
    {
        if (request.HttpContext.User.Identity?.IsAuthenticated != true) return Results.Challenge();
        var ownProfile = long.TryParse(request.HttpContext.User.FindFirst("sub")?.Value, out var subjectId) && subjectId == userId;
        if (!request.HttpContext.User.IsInRole("ADMIN") && !ownProfile)
            return Results.Forbid();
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
    if (profile is null || profile.Id < 1 || string.IsNullOrWhiteSpace(profile.Email) || profile.Email.Trim().Length > 320 || !profile.Email.Contains('@') || string.IsNullOrWhiteSpace(profile.FullName) || profile.FullName.Trim().Length > 200 || !new[] { "CUSTOMER", "ADMIN", "OPERATOR" }.Contains(profile.Role) || profile.Phone?.Length > 30)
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
