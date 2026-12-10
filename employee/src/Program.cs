using System.Text.Json.Serialization;
using Bus.Api;
using Npgsql;

var app = ApiHost.Create(args, "employee", true, builder =>
{
    BrokerTransport.Add(builder.Services, "employee", consume: false);
    builder.Services.AddSingleton<IOutboxBusinessHandler, EmployeeProfileInbox>();
    builder.Services.AddHttpClient("auth-session", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
    builder.Services.AddHttpClient("catalog", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("CATALOG_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
    builder.Services.AddHttpClient("booking-report", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("BOOKING_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
    builder.Services.AddHttpClient("ticket-report", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("TICKET_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
});
var db = app.Services.GetRequiredService<NpgsqlDataSource>();
await using (var schema = db.CreateCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "db", "employee.schema.sql")))) await schema.ExecuteNonQueryAsync();
await OutboxInfrastructure.InitializeAsync(app);
EmployeeAttendanceEndpoints.Map(app);
EmployeeShiftReports.Map(app);

app.MapGet("/employees/me", async Task<IResult> (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
    await using var cmd = store.CreateCommand("SELECT id,email,operator_id,full_name,phone,auth_active FROM employees WHERE id=@id");
    cmd.Parameters.AddWithValue("id", StaffAccess.AccountId(request)); var rows = await ApiHost.ReadRows(cmd);
    return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
});
app.MapPatch("/employees/me", async Task<IResult> (HttpRequest request, ProfileInput input, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
    if (input.FullName is null || input.FullName.Length is < 1 or > 200 || input.Phone is { Length: > 30 }) return Results.BadRequest();
    await using var cmd = store.CreateCommand("UPDATE employees SET full_name=@name,phone=@phone,updated_at=now() WHERE id=@id RETURNING id,email,operator_id,full_name,phone");
    cmd.Parameters.AddWithValue("id", StaffAccess.AccountId(request)); cmd.Parameters.AddWithValue("name", input.FullName.Trim()); cmd.Parameters.AddWithValue("phone", (object?)input.Phone?.Trim() ?? DBNull.Value);
    var rows = await ApiHost.ReadRows(cmd); return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
});
app.MapGet("/employees/me/shifts", async Task<IResult> (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
    await using var cmd = store.CreateCommand("SELECT s.* FROM shifts s JOIN employees e ON e.id=s.employee_id WHERE s.employee_id=@id AND s.operator_id=e.operator_id ORDER BY starts_at DESC LIMIT 100");
    cmd.Parameters.AddWithValue("id", StaffAccess.AccountId(request)); return Results.Ok(await ApiHost.ReadRows(cmd));
});
app.MapGet("/employees/me/shifts/{id:long}", async Task<IResult> (long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
    await using var cmd = store.CreateCommand("SELECT s.* FROM shifts s JOIN employees e ON e.id=s.employee_id WHERE s.id=@shift AND s.employee_id=@id AND s.operator_id=e.operator_id");
    cmd.Parameters.AddWithValue("shift", id); cmd.Parameters.AddWithValue("id", StaffAccess.AccountId(request));
    var rows = await ApiHost.ReadRows(cmd); return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
});
app.MapGet("/admin/employees", async Task<IResult> (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (error is not null) return error;
    await using var cmd = store.CreateCommand("SELECT id,email,operator_id,full_name,phone,auth_active FROM employees ORDER BY id LIMIT 100"); return Results.Ok(await ApiHost.ReadRows(cmd));
});
app.MapPatch("/admin/employees/{id:long}/operator", async Task<IResult> (long id, HttpRequest request, OperatorInput input, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (error is not null) return error;
    if (id < 1 || input.OperatorId < 1) return Results.BadRequest();
    using var check = new HttpRequestMessage(HttpMethod.Get, $"/operators/{input.OperatorId}");
    check.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
    HttpResponseMessage response;
    try { response = await clients.CreateClient("catalog").SendAsync(check); }
    catch (HttpRequestException) { return Results.StatusCode(503); }
    using (response)
    {
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return Results.Conflict(new { error = "Operator missing" });
        if (!response.IsSuccessStatusCode) return Results.StatusCode(503);
        using var json = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        if (!json.RootElement.TryGetProperty("status", out var status) || status.GetString() != "ACTIVE") return Results.Conflict(new { error = "Operator inactive" });
    }
    await using var cmd = store.CreateCommand("UPDATE employees SET operator_id=@op,updated_at=now() WHERE id=@id RETURNING id,email,operator_id");
    cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("op", input.OperatorId);
    var rows = await ApiHost.ReadRows(cmd); return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
});
app.MapPost("/admin/employees/{id:long}/shifts", async Task<IResult> (long id, HttpRequest request, ShiftInput input, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (error is not null) return error;
    if (id < 1 || input.OperatorId < 1 || input.EndsAt <= input.StartsAt || input.StartsAt.Offset != TimeSpan.Zero || input.EndsAt.Offset != TimeSpan.Zero) return Results.BadRequest();
    await using var cmd = store.CreateCommand("INSERT INTO shifts(employee_id,operator_id,starts_at,ends_at) SELECT id,@op,@start,@end FROM employees WHERE id=@id AND operator_id=@op AND auth_active RETURNING *");
    cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("op", input.OperatorId); cmd.Parameters.AddWithValue("start", input.StartsAt.UtcDateTime); cmd.Parameters.AddWithValue("end", input.EndsAt.UtcDateTime);
    try { var rows = await ApiHost.ReadRows(cmd); return rows.Count == 0 ? Results.Conflict(new { error = "Employee/operator mismatch or inactive" }) : Results.Created($"/admin/employees/{id}/shifts/{rows[0]["id"]}", rows[0]); }
    catch (PostgresException ex) when (ex.SqlState == "23P01") { return Results.Conflict(new { error = "Overlapping shift" }); }
});
app.Run();

public sealed record ProfileInput([property: JsonPropertyName("full_name")] string? FullName, string? Phone);
public sealed record OperatorInput([property: JsonPropertyName("operator_id")] long OperatorId);
public sealed record ShiftInput([property: JsonPropertyName("operator_id")] long OperatorId, [property: JsonPropertyName("starts_at")] DateTimeOffset StartsAt, [property: JsonPropertyName("ends_at")] DateTimeOffset EndsAt);
