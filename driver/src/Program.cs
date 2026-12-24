using System.Text.Json.Serialization;
using Bus.Api;
using BusBooking.Contracts.Catalog.V1;
using Grpc.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Npgsql;

var app = ApiHost.Create(args, "driver", true, builder =>
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(3000, listen => listen.Protocols = HttpProtocols.Http1);
        options.ListenAnyIP(int.Parse(Environment.GetEnvironmentVariable("GRPC_PORT") ?? "50055"), listen => listen.Protocols = HttpProtocols.Http2);
    });
    builder.Services.AddGrpc();
    builder.Services.AddSingleton<IOutboxBusinessHandler, DriverProfileInbox>();
    builder.Services.AddHttpClient("auth-session", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
    builder.Services.AddHttpClient("auth-account", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
    builder.Services.AddGrpcClient<RouteQuery.RouteQueryClient>(o => o.Address = new Uri(Environment.GetEnvironmentVariable("CATALOG_GRPC_URL")!));
});
var db = app.Services.GetRequiredService<NpgsqlDataSource>();
await using (var schema = db.CreateCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "db", "driver.schema.sql")))) await schema.ExecuteNonQueryAsync();
await OutboxInfrastructure.InitializeAsync(app);
app.MapGrpcService<DriverEligibilityGrpcService>();

app.MapGet("/drivers/me", async Task<IResult> (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "DRIVER"); if (error is not null) return error;
    await using var cmd = store.CreateCommand("SELECT id,email,operator_id,full_name,phone,auth_active FROM drivers WHERE id=@id");
    cmd.Parameters.AddWithValue("id", StaffAccess.AccountId(request));
    var rows = await ApiHost.ReadRows(cmd); return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
});
app.MapPatch("/drivers/me", async Task<IResult> (HttpRequest request, ProfileInput input, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "DRIVER"); if (error is not null) return error;
    if (input.FullName is null || input.FullName.Length is < 1 or > 200 || input.Phone is { Length: > 30 }) return Results.BadRequest();
    await using var cmd = store.CreateCommand("UPDATE drivers SET full_name=@name,phone=@phone,updated_at=now() WHERE id=@id RETURNING id,email,operator_id,full_name,phone");
    cmd.Parameters.AddWithValue("id", StaffAccess.AccountId(request)); cmd.Parameters.AddWithValue("name", input.FullName.Trim());
    cmd.Parameters.AddWithValue("phone", (object?)input.Phone?.Trim() ?? DBNull.Value);
    var rows = await ApiHost.ReadRows(cmd); return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
});
app.MapGet("/admin/drivers", async Task<IResult> (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (error is not null) return error;
    await using var cmd = store.CreateCommand("SELECT id,email,operator_id,full_name,phone,auth_active FROM drivers ORDER BY id LIMIT 100"); return Results.Ok(await ApiHost.ReadRows(cmd));
});
app.MapPatch("/admin/drivers/{id:long}/operator", async Task<IResult> (long id, HttpRequest request, OperatorInput input, IHttpClientFactory clients, NpgsqlDataSource store, RouteQuery.RouteQueryClient catalog) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (error is not null) return error;
    if (id < 1 || input.OperatorId < 1) return Results.BadRequest();
    try { var op = await catalog.GetOperatorSnapshotAsync(new() { OperatorId = input.OperatorId }, new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } }, deadline: DateTime.UtcNow.AddSeconds(3)); if (!op.Active) return Results.Conflict(new { error = "Operator inactive" }); }
    catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound) { return Results.Conflict(new { error = "Operator missing" }); }
    catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded) { return Results.StatusCode(503); }
    await using var cmd = store.CreateCommand("UPDATE drivers SET operator_id=@op,updated_at=now() WHERE id=@id RETURNING id,email,operator_id");
    cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("op", input.OperatorId);
    var rows = await ApiHost.ReadRows(cmd); return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
});
app.MapPost("/admin/drivers/{id:long}/licenses", async Task<IResult> (long id, HttpRequest request, LicenseInput input, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (error is not null) return error;
    if (id < 1 || string.IsNullOrWhiteSpace(input.LicenseNumber) || input.LicenseNumber.Length > 80 || string.IsNullOrWhiteSpace(input.LicenseClass) || input.LicenseClass.Length > 20) return Results.BadRequest();
    await using var cmd = store.CreateCommand("INSERT INTO driving_licenses(driver_id,license_number,license_class,expires_on) VALUES (@id,@number,@class,@expiry) RETURNING id,driver_id,license_number,license_class,expires_on");
    cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("number", input.LicenseNumber.Trim()); cmd.Parameters.AddWithValue("class", input.LicenseClass.Trim()); cmd.Parameters.AddWithValue("expiry", input.ExpiresOn);
    try { return Results.Created($"/admin/drivers/{id}/licenses", (await ApiHost.ReadRows(cmd))[0]); }
    catch (PostgresException ex) when (ex.SqlState == "23503") { return Results.NotFound(); }
});
app.MapGet("/internal/drivers/{id:long}/eligibility", async Task<IResult> (long id, HttpRequest request, DateOnly on, NpgsqlDataSource store) =>
{
    if (!ApiHost.Authorized(request)) return Results.Unauthorized();
    await using var cmd = store.CreateCommand("SELECT d.operator_id,d.auth_active,EXISTS(SELECT 1 FROM driving_licenses l WHERE l.driver_id=d.id AND l.expires_on>=@on) AS license_valid FROM drivers d WHERE d.id=@id");
    cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("on", on);
    var rows = await ApiHost.ReadRows(cmd); if (rows.Count == 0) return Results.NotFound();
    var row = rows[0]; return Results.Ok(new { driver_id = id, operator_id = row["operator_id"], eligible = row["operator_id"] is not null && (bool)row["auth_active"]! && (bool)row["license_valid"]! });
});
app.MapGet("/internal/drivers/{id:long}/scope", async Task<IResult> (long id, HttpRequest request, NpgsqlDataSource store) =>
{
    if (!ApiHost.Authorized(request)) return Results.Unauthorized();
    await using var cmd = store.CreateCommand("SELECT operator_id,auth_active FROM drivers WHERE id=@id");
    cmd.Parameters.AddWithValue("id", id); var rows = await ApiHost.ReadRows(cmd);
    return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
});
app.MapPost("/admin/drivers/{id:long}/unavailability", async Task<IResult> (long id, HttpRequest request, UnavailabilityInput input, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (error is not null) return error;
    if (id < 1 || input.StartsAt.Offset != TimeSpan.Zero || input.EndsAt.Offset != TimeSpan.Zero || input.EndsAt <= input.StartsAt) return Results.BadRequest();
    await using var cmd = store.CreateCommand("INSERT INTO driver_availabilities(driver_id,starts_at,ends_at,kind) VALUES (@id,@start,@end,'UNAVAILABLE') RETURNING *");
    cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("start", input.StartsAt.UtcDateTime); cmd.Parameters.AddWithValue("end", input.EndsAt.UtcDateTime);
    try { return Results.Created($"/admin/drivers/{id}/unavailability", (await ApiHost.ReadRows(cmd))[0]); }
    catch (PostgresException ex) when (ex.SqlState == "23503") { return Results.NotFound(); }
    catch (PostgresException ex) when (ex.SqlState == "23P01") { return Results.Conflict(new { error = "Overlapping unavailability" }); }
});
app.Run();

public sealed record ProfileInput([property: JsonPropertyName("full_name")] string? FullName, string? Phone);
public sealed record OperatorInput([property: JsonPropertyName("operator_id")] long OperatorId);
public sealed record LicenseInput([property: JsonPropertyName("license_number")] string LicenseNumber, [property: JsonPropertyName("license_class")] string LicenseClass, [property: JsonPropertyName("expires_on")] DateOnly ExpiresOn);
public sealed record UnavailabilityInput([property: JsonPropertyName("starts_at")] DateTimeOffset StartsAt, [property: JsonPropertyName("ends_at")] DateTimeOffset EndsAt);
