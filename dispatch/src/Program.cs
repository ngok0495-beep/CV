using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Bus.Api;
using BusBooking.Contracts.Driver.V1;
using BusBooking.Contracts.Fleet.V1;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Npgsql;

var app = ApiHost.Create(args, "dispatch", true, builder =>
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(3000, listen => listen.Protocols = HttpProtocols.Http1);
        options.ListenAnyIP(int.Parse(Environment.GetEnvironmentVariable("GRPC_PORT") ?? "50056"), listen => listen.Protocols = HttpProtocols.Http2);
    });
    builder.Services.AddGrpc();
    builder.Services.AddSingleton<IOutboxBusinessHandler, DispatchTripInbox>();
    builder.Services.AddHttpClient("auth-session", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
    builder.Services.AddHttpClient("driver-scope", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("DRIVER_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
    builder.Services.AddHttpClient("employee-scope", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("EMPLOYEE_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
    builder.Services.AddGrpcClient<TripQuery.TripQueryClient>(o => o.Address = new Uri(Environment.GetEnvironmentVariable("TRIP_GRPC_URL")!));
    builder.Services.AddGrpcClient<VehicleQuery.VehicleQueryClient>(o => o.Address = new Uri(Environment.GetEnvironmentVariable("FLEET_GRPC_URL")!));
    builder.Services.AddGrpcClient<DriverEligibility.DriverEligibilityClient>(o => o.Address = new Uri(Environment.GetEnvironmentVariable("DRIVER_GRPC_URL")!));
});
app.MapGet("/internal/reporting/driver-trips/{driverId:long}", async Task<IResult> (long driverId, HttpRequest request, NpgsqlDataSource store) =>
{
    if (!ApiHost.Authorized(request)) return Results.Unauthorized();
    await using var command = store.CreateCommand("""
        SELECT trip_id,operator_id,status,starts_at FROM trip_assignments
        WHERE driver_id=@driver AND status IN ('ASSIGNED','ACCEPTED','COMPLETED')
        ORDER BY starts_at DESC LIMIT 1000
        """);
    command.Parameters.AddWithValue("driver", driverId);
    return Results.Ok(await ApiHost.ReadRows(command));
});
var db = app.Services.GetRequiredService<NpgsqlDataSource>();
await using (var schema = db.CreateCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "db", "dispatch.schema.sql")))) await schema.ExecuteNonQueryAsync();
await OutboxInfrastructure.InitializeAsync(app);
app.MapGrpcService<AssignmentQueryGrpcService>();
AssignmentReplacement.Map(app);

app.MapPut("/admin/trips/{id:long}/assignment", async Task<IResult> (long id, AssignmentInput input, HttpRequest request,
    IHttpClientFactory clients, NpgsqlDataSource store, TripQuery.TripQueryClient trips,
    VehicleQuery.VehicleQueryClient vehicles, DriverEligibility.DriverEligibilityClient drivers) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (error is not null) return error;
    if (id < 1 || input.DriverId < 1 || input.VehicleId < 1 ||
        !Guid.TryParse(request.Headers["Idempotency-Key"], out var key) || key == Guid.Empty) return Results.BadRequest(new { error = "Valid ids and Idempotency-Key UUID required" });
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{id}|{input.VehicleId}|{input.DriverId}"))).ToLowerInvariant();
    var replay = await Existing(store, key);
    if (replay is not null) return replay["request_hash"]?.ToString() == hash ? Results.Ok(replay) : Results.Conflict(new { error = "Idempotency key reused with different assignment" });
    AssignmentTripSnapshot trip;
    VehicleSnapshot vehicle;
    DriverEligibilityReply driver;
    var metadata = new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } };
    try
    {
        trip = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = id }, metadata, deadline: DateTime.UtcNow.AddSeconds(3));
        if (trip.Status != "SCHEDULED" || trip.VehicleId != input.VehicleId)
            return Results.Conflict(new { error = "Trip is not scheduled with this vehicle" });
        vehicle = await vehicles.GetVehicleSnapshotAsync(new()
        {
            VehicleId = input.VehicleId, DepartureAtUtc = trip.DepartureAtUtc, ArrivalAtUtc = trip.ArrivalAtUtc
        }, metadata, deadline: DateTime.UtcNow.AddSeconds(3));
        driver = await drivers.GetDriverEligibilityAsync(new()
        {
            DriverId = input.DriverId, DepartureAtUtc = trip.DepartureAtUtc, ArrivalAtUtc = trip.ArrivalAtUtc
        }, metadata, deadline: DateTime.UtcNow.AddSeconds(3));
    }
    catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound) { return Results.Conflict(new { error = "Trip, vehicle or driver missing" }); }
    catch (RpcException ex) when (ex.StatusCode == StatusCode.FailedPrecondition) { return Results.Conflict(new { error = ex.Status.Detail }); }
    catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded) { return Results.StatusCode(503); }
    if (!driver.Eligible || driver.OperatorId != trip.OperatorId || vehicle.OperatorId != trip.OperatorId)
        return Results.Conflict(new { error = "Driver, vehicle and trip must be available for one operator" });
    if (!DateTime.TryParse(trip.DepartureAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var start)
        || !DateTime.TryParse(trip.ArrivalAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var end)
        || start <= DateTime.UtcNow || end <= start) return Results.Conflict(new { error = "Invalid trip schedule" });
    try
    {
        await using var connection = await store.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var insert = new NpgsqlCommand("""
            INSERT INTO trip_assignments(trip_id,operator_id,vehicle_id,driver_id,starts_at,ends_at,idempotency_key,request_hash)
            VALUES (@trip,@operator,@vehicle,@driver,@start,@end,@key,@hash) RETURNING *
            """, connection, transaction);
        insert.Parameters.AddWithValue("trip", id); insert.Parameters.AddWithValue("operator", trip.OperatorId);
        insert.Parameters.AddWithValue("vehicle", input.VehicleId); insert.Parameters.AddWithValue("driver", input.DriverId);
        insert.Parameters.AddWithValue("start", start); insert.Parameters.AddWithValue("end", end);
        insert.Parameters.AddWithValue("key", key); insert.Parameters.AddWithValue("hash", hash);
        var row = (await ApiHost.ReadRows(insert))[0];
        var assignmentId = long.Parse(row["id"]!.ToString()!, CultureInfo.InvariantCulture);
        foreach (var resource in new[] { (Type: "DRIVER", Id: input.DriverId), (Type: "VEHICLE", Id: input.VehicleId) })
        {
            await using var reserve = new NpgsqlCommand("""
                INSERT INTO resource_reservations(assignment_id,resource_type,resource_id,starts_at,ends_at)
                VALUES (@assignment,@type,@id,@start,@end)
                """, connection, transaction);
            reserve.Parameters.AddWithValue("assignment", assignmentId); reserve.Parameters.AddWithValue("type", resource.Type);
            reserve.Parameters.AddWithValue("id", resource.Id); reserve.Parameters.AddWithValue("start", start); reserve.Parameters.AddWithValue("end", end);
            await reserve.ExecuteNonQueryAsync();
        }
        await using var history = new NpgsqlCommand("INSERT INTO assignment_history(assignment_id,to_status,actor_id) VALUES (@id,'ASSIGNED',@actor)", connection, transaction);
        history.Parameters.AddWithValue("id", assignmentId); history.Parameters.AddWithValue("actor", StaffAccess.AccountId(request));
        await history.ExecuteNonQueryAsync();
        await OutboxInfrastructure.EnqueueAsync(connection, transaction, "dispatch", "assignment.created", assignmentId,
            new { assignment_id = assignmentId, trip_id = id, driver_id = input.DriverId, vehicle_id = input.VehicleId, operator_id = trip.OperatorId });
        await transaction.CommitAsync();
        return Results.Created($"/admin/trips/{id}/assignment", row);
    }
    catch (PostgresException ex) when (ex.SqlState is "23505" or "23P01" or "40P01")
    {
        replay = await Existing(store, key);
        return replay is not null && replay["request_hash"]?.ToString() == hash ? Results.Ok(replay)
            : Results.Conflict(new { error = "Trip, vehicle or driver already reserved" });
    }
});

app.MapGet("/admin/trips/{id:long}/assignment", async Task<IResult> (long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (error is not null) return error;
    await using var cmd = store.CreateCommand("SELECT * FROM trip_assignments WHERE trip_id=@id AND status IN ('ASSIGNED','ACCEPTED')");
    cmd.Parameters.AddWithValue("id", id); var rows = await ApiHost.ReadRows(cmd);
    return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
});

app.MapGet("/drivers/me/assignments", async Task<IResult> (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "DRIVER"); if (error is not null) return error;
    var (operatorId, scopeError) = await DriverScopeAsync(request, clients);
    if (scopeError is not null) return scopeError;
    if (operatorId is null) return Results.Ok(Array.Empty<object>());
    await using var cmd = store.CreateCommand("SELECT id,trip_id,operator_id,vehicle_id,driver_id,starts_at,ends_at,status FROM trip_assignments WHERE driver_id=@id AND operator_id=@op AND status IN ('ASSIGNED','ACCEPTED') ORDER BY starts_at LIMIT 100");
    cmd.Parameters.AddWithValue("id", StaffAccess.AccountId(request)); cmd.Parameters.AddWithValue("op", operatorId.Value);
    return Results.Ok(await ApiHost.ReadRows(cmd));
});
app.MapGet("/employee/dispatch", async Task<IResult> (HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store) =>
{
    var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
    var (operatorId, _, scopeError) = await EmployeeOperatorScope.GetAsync(request, clients);
    if (scopeError is not null) return scopeError;
    await using var cmd = store.CreateCommand("""
        SELECT id,trip_id,vehicle_id,driver_id,starts_at,ends_at,status FROM trip_assignments
        WHERE operator_id=@operator AND status IN ('ASSIGNED','ACCEPTED') ORDER BY starts_at LIMIT 100
        """);
    cmd.Parameters.AddWithValue("operator", operatorId!.Value);
    return Results.Ok(await ApiHost.ReadRows(cmd));
});
app.MapPost("/assignments/{id:long}/accept", async Task<IResult> (long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store) =>
    await ChangeAssignment(id, "ACCEPTED", request, clients, store));
app.MapPost("/assignments/{id:long}/decline", async Task<IResult> (long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store) =>
    await ChangeAssignment(id, "DECLINED", request, clients, store));
app.Run();

static async Task<Dictionary<string, object?>?> Existing(NpgsqlDataSource store, Guid key)
{
    await using var cmd = store.CreateCommand("SELECT * FROM trip_assignments WHERE idempotency_key=@key");
    cmd.Parameters.AddWithValue("key", key); var rows = await ApiHost.ReadRows(cmd);
    return rows.Count == 0 ? null : rows[0];
}
static async Task<(long? OperatorId, IResult? Error)> DriverScopeAsync(HttpRequest request, IHttpClientFactory clients)
{
    using var scopeRequest = new HttpRequestMessage(HttpMethod.Get, $"/internal/drivers/{StaffAccess.AccountId(request)}/scope");
    scopeRequest.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
    try
    {
        using var response = await clients.CreateClient("driver-scope").SendAsync(scopeRequest);
        if (!response.IsSuccessStatusCode) return (null, Results.StatusCode(503));
        using var payload = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        if (!payload.RootElement.GetProperty("auth_active").GetBoolean()) return (null, Results.Forbid());
        if (!payload.RootElement.TryGetProperty("operator_id", out var value) || value.ValueKind == System.Text.Json.JsonValueKind.Null)
            return (null, null);
        return (long.Parse(value.GetString()!, CultureInfo.InvariantCulture), null);
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return (null, Results.StatusCode(503)); }
}
static async Task<IResult> ChangeAssignment(long id, string target, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource store)
{
    var error = await StaffAccess.RequireAsync(request, clients, "DRIVER"); if (error is not null) return error;
    if (id < 1) return Results.BadRequest();
    var (operatorId, scopeError) = await DriverScopeAsync(request, clients);
    if (scopeError is not null) return scopeError;
    if (operatorId is null) return Results.NotFound();
    await using var connection = await store.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    await using var read = new NpgsqlCommand("SELECT id,trip_id,driver_id,operator_id,vehicle_id,status FROM trip_assignments WHERE id=@id FOR UPDATE", connection, transaction);
    read.Parameters.AddWithValue("id", id);
    var rows = await ApiHost.ReadRows(read);
    if (rows.Count == 0) return Results.NotFound();
    var row = rows[0];
    if (long.Parse(row["driver_id"]!.ToString()!, CultureInfo.InvariantCulture) != StaffAccess.AccountId(request)
        || long.Parse(row["operator_id"]!.ToString()!, CultureInfo.InvariantCulture) != operatorId) return Results.NotFound();
    var status = row["status"]!.ToString()!;
    if (status == target) return Results.Ok(new { id, status });
    if (status != "ASSIGNED") return Results.Conflict(new { error = "Assignment transition rejected" });
    await using var update = new NpgsqlCommand("UPDATE trip_assignments SET status=@status WHERE id=@id", connection, transaction);
    update.Parameters.AddWithValue("id", id); update.Parameters.AddWithValue("status", target);
    await update.ExecuteNonQueryAsync();
    if (target == "DECLINED")
    {
        await using var release = new NpgsqlCommand("UPDATE resource_reservations SET active=false WHERE assignment_id=@id AND active", connection, transaction);
        release.Parameters.AddWithValue("id", id); await release.ExecuteNonQueryAsync();
    }
    await using var history = new NpgsqlCommand("INSERT INTO assignment_history(assignment_id,from_status,to_status,actor_id) VALUES (@id,@from,@to,@actor)", connection, transaction);
    history.Parameters.AddWithValue("id", id); history.Parameters.AddWithValue("from", status);
    history.Parameters.AddWithValue("to", target); history.Parameters.AddWithValue("actor", StaffAccess.AccountId(request));
    await history.ExecuteNonQueryAsync();
    await OutboxInfrastructure.EnqueueAsync(connection, transaction, "dispatch", target == "ACCEPTED" ? "assignment.accepted" : "assignment.declined", id,
        new { assignment_id = id, trip_id = long.Parse(row["trip_id"]!.ToString()!, CultureInfo.InvariantCulture),
            driver_id = StaffAccess.AccountId(request), operator_id = operatorId.Value,
            vehicle_id = long.Parse(row["vehicle_id"]!.ToString()!, CultureInfo.InvariantCulture), status = target });
    await transaction.CommitAsync();
    return Results.Ok(new { id, status = target });
}
public sealed record AssignmentInput([property: JsonPropertyName("driver_id")] long DriverId, [property: JsonPropertyName("vehicle_id")] long VehicleId);
