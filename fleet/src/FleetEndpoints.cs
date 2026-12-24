using System.Text.Json.Serialization;
using Bus.Api;
using BusBooking.Contracts.Catalog.V1;
using Grpc.Core;
using Npgsql;
using NpgsqlTypes;

public static class FleetEndpoints
{
    public sealed record VehicleInput(
        [property: JsonPropertyName("operator_id")] long OperatorId,
        [property: JsonPropertyName("plate_number")] string PlateNumber,
        [property: JsonPropertyName("bus_type")] string BusType,
        [property: JsonPropertyName("total_seats")] int TotalSeats);
    public sealed record VehicleUpdate(
        [property: JsonPropertyName("plate_number")] string? PlateNumber,
        [property: JsonPropertyName("bus_type")] string? BusType,
        [property: JsonPropertyName("status")] string? Status);
    public sealed record SeatInput(
        [property: JsonPropertyName("vehicle_id")] long VehicleId,
        [property: JsonPropertyName("seat_code")] string SeatCode,
        [property: JsonPropertyName("floor")] short Floor,
        [property: JsonPropertyName("row_no")] short RowNo,
        [property: JsonPropertyName("col_no")] short ColNo);
    public sealed record LegacySeatInput(
        [property: JsonPropertyName("bus_id")] long BusId,
        [property: JsonPropertyName("seat_code")] string SeatCode,
        [property: JsonPropertyName("floor")] short Floor,
        [property: JsonPropertyName("row_no")] short RowNo,
        [property: JsonPropertyName("col_no")] short ColNo);
    public sealed record SeatUpdate(
        [property: JsonPropertyName("seat_code")] string? SeatCode,
        [property: JsonPropertyName("floor")] short? Floor,
        [property: JsonPropertyName("row_no")] short? RowNo,
        [property: JsonPropertyName("col_no")] short? ColNo);
    public sealed record MaintenanceInput(
        [property: JsonPropertyName("starts_at")] DateTime StartsAt,
        [property: JsonPropertyName("ends_at")] DateTime EndsAt,
        [property: JsonPropertyName("reason")] string Reason);

    public static void Map(WebApplication app)
    {
        app.MapPost("/vehicles", async Task<IResult> (HttpRequest request, VehicleInput input, NpgsqlDataSource db,
            RouteQuery.RouteQueryClient catalog) => ApiHost.Authorized(request)
                ? await CreateVehicle(input, db, catalog) : Results.Unauthorized());
        app.MapPost("/buses", async Task<IResult> (HttpRequest request, VehicleInput input, NpgsqlDataSource db,
            RouteQuery.RouteQueryClient catalog) => ApiHost.Authorized(request)
                ? await CreateVehicle(input, db, catalog) : Results.Unauthorized());
        app.MapPost("/seat_layouts", async Task<IResult> (HttpRequest request, SeatInput input, NpgsqlDataSource db) =>
            ApiHost.Authorized(request) ? await AddSeat(input, db) : Results.Unauthorized());
        app.MapPost("/seat_templates", async Task<IResult> (HttpRequest request, LegacySeatInput input, NpgsqlDataSource db) =>
            ApiHost.Authorized(request)
                ? await AddSeat(new SeatInput(input.BusId,input.SeatCode,input.Floor,input.RowNo,input.ColNo), db)
                : Results.Unauthorized());
        app.MapPost("/admin/vehicles", async Task<IResult> (HttpRequest request, VehicleInput input,
            NpgsqlDataSource db, RouteQuery.RouteQueryClient catalog, IHttpClientFactory clients) =>
        {
            var error = await AdminError(request, clients);
            return error ?? await CreateVehicle(input, db, catalog);
        });
        app.MapPost("/admin/seat-layouts", async Task<IResult> (HttpRequest request, SeatInput input,
            NpgsqlDataSource db, IHttpClientFactory clients) =>
        {
            var error = await AdminError(request, clients);
            return error ?? await AddSeat(input, db);
        });
        app.MapGet("/vehicles/{id:long}", async Task<IResult> (long id, NpgsqlDataSource db) => await Vehicle(db, id));
        app.MapGet("/admin/vehicles", async Task<IResult> (HttpRequest request, NpgsqlDataSource db,
            IHttpClientFactory clients) =>
        {
            var error = await AdminError(request, clients);
            if (error is not null) return error;
            var plate = request.Query["plate_number"].ToString().Trim();
            if (plate.Length > 30) return Results.BadRequest(new { error = "Invalid plate number" });
            await using var command = db.CreateCommand(plate.Length == 0
                ? "SELECT * FROM vehicles ORDER BY id DESC LIMIT 100"
                : "SELECT * FROM vehicles WHERE plate_number = @plate ORDER BY id DESC LIMIT 100");
            if (plate.Length > 0) command.Parameters.AddWithValue("plate", plate);
            return Results.Ok(await ApiHost.ReadRows(command));
        });
        app.MapGet("/admin/seat-layouts", async Task<IResult> (HttpRequest request, long vehicle_id,
            NpgsqlDataSource db, IHttpClientFactory clients) =>
        {
            var error = await AdminError(request, clients);
            if (error is not null) return error;
            await using var command = db.CreateCommand("SELECT * FROM seat_layouts WHERE vehicle_id=@id ORDER BY floor,row_no,col_no");
            command.Parameters.AddWithValue("id", vehicle_id);
            return Results.Ok(await ApiHost.ReadRows(command));
        });
        app.MapPatch("/admin/vehicles/{id:long}", UpdateVehicle);
        app.MapPatch("/admin/seat-layouts/{id:long}", UpdateSeat);
        app.MapPost("/admin/vehicles/{id:long}/maintenance", AddMaintenance);
    }

    private static async Task<IResult> CreateVehicle(VehicleInput input, NpgsqlDataSource db,
        RouteQuery.RouteQueryClient catalog)
    {
        if (input.OperatorId < 1 || string.IsNullOrWhiteSpace(input.PlateNumber) || input.PlateNumber.Length > 30
            || string.IsNullOrWhiteSpace(input.BusType) || input.BusType.Length > 80
            || input.TotalSeats is < 1 or > 100)
            return Results.BadRequest(new { error = "Invalid vehicle" });
        try
        {
            var owner = await catalog.GetOperatorSnapshotAsync(new GetOperatorSnapshotRequest { OperatorId = input.OperatorId },
                Key(), deadline: DateTime.UtcNow.AddSeconds(3));
            if (!owner.Active) return Results.Conflict(new { error = "Operator is inactive" });
        }
        catch (RpcException error) when (error.StatusCode == StatusCode.NotFound)
        { return Results.Conflict(new { error = "Operator does not exist" }); }
        catch (RpcException error) when (error.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
        { return Results.StatusCode(503); }
        await using var command = db.CreateCommand("""
            INSERT INTO vehicles(operator_id,plate_number,bus_type,total_seats)
            VALUES (@operator,@plate,@type,@seats) RETURNING *
            """);
        command.Parameters.AddWithValue("operator", input.OperatorId);
        command.Parameters.AddWithValue("plate", input.PlateNumber.Trim());
        command.Parameters.AddWithValue("type", input.BusType.Trim());
        command.Parameters.AddWithValue("seats", input.TotalSeats);
        var row = (await ApiHost.ReadRows(command))[0];
        return Results.Created($"/vehicles/{row["id"]}", row);
    }

    private static async Task<IResult> AddSeat(SeatInput input, NpgsqlDataSource db)
    {
        if (input.VehicleId < 1 || string.IsNullOrWhiteSpace(input.SeatCode) || input.SeatCode.Length > 20
            || input.Floor < 1 || input.RowNo < 1 || input.ColNo < 1)
            return Results.BadRequest(new { error = "Invalid seat layout" });
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var parent = new NpgsqlCommand("SELECT total_seats,status FROM vehicles WHERE id=@id FOR UPDATE", connection, transaction);
        parent.Parameters.AddWithValue("id", input.VehicleId);
        int capacity;
        await using (var reader = await parent.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) return Results.NotFound();
            capacity = reader.GetInt32(0);
            if (reader.GetString(1) == "RETIRED") return Results.Conflict(new { error = "Vehicle is retired" });
        }
        await using var count = new NpgsqlCommand("SELECT count(*) FROM seat_layouts WHERE vehicle_id=@id", connection, transaction);
        count.Parameters.AddWithValue("id", input.VehicleId);
        if ((long)(await count.ExecuteScalarAsync())! >= capacity)
            return Results.Conflict(new { error = "Seat layout already has the declared capacity" });
        await using var insert = new NpgsqlCommand("""
            INSERT INTO seat_layouts(vehicle_id,seat_code,floor,row_no,col_no)
            VALUES (@vehicle,@code,@floor,@row,@col) RETURNING *
            """, connection, transaction);
        insert.Parameters.AddWithValue("vehicle", input.VehicleId);
        insert.Parameters.AddWithValue("code", input.SeatCode.Trim());
        insert.Parameters.AddWithValue("floor", input.Floor);
        insert.Parameters.AddWithValue("row", input.RowNo);
        insert.Parameters.AddWithValue("col", input.ColNo);
        var row = (await ApiHost.ReadRows(insert))[0];
        await using var bump = new NpgsqlCommand("UPDATE vehicles SET version=version+1 WHERE id=@id", connection, transaction);
        bump.Parameters.AddWithValue("id", input.VehicleId);
        await bump.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        return Results.Created($"/admin/seat-layouts/{row["id"]}", row);
    }

    private static async Task<IResult> Vehicle(NpgsqlDataSource db, long id)
    {
        await using var command = db.CreateCommand("SELECT id,operator_id,plate_number,bus_type,total_seats,status,version FROM vehicles WHERE id=@id");
        command.Parameters.AddWithValue("id", id);
        var rows = await ApiHost.ReadRows(command);
        if (rows.Count == 0) return Results.NotFound();
        await using var seats = db.CreateCommand("SELECT seat_code,floor,row_no,col_no FROM seat_layouts WHERE vehicle_id=@id ORDER BY floor,row_no,col_no");
        seats.Parameters.AddWithValue("id", id);
        rows[0]["seats"] = await ApiHost.ReadRows(seats);
        return Results.Ok(rows[0]);
    }

    private static async Task<IResult> UpdateVehicle(HttpRequest request, long id, VehicleUpdate input,
        NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var error = await AdminError(request, clients);
        if (error is not null) return error;
        if (id < 1 || (input.PlateNumber is null && input.BusType is null && input.Status is null)
            || input.PlateNumber is { Length: > 30 } || input.BusType is { Length: > 80 }
            || input.Status is not null and not ("ACTIVE" or "MAINTENANCE" or "RETIRED"))
            return Results.BadRequest(new { error = "Invalid vehicle update" });
        await using var command = db.CreateCommand("""
            UPDATE vehicles SET plate_number=COALESCE(@plate,plate_number),
                bus_type=COALESCE(@type,bus_type),status=COALESCE(@status,status),version=version+1
            WHERE id=@id RETURNING *
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.Add(new NpgsqlParameter("plate", NpgsqlDbType.Varchar) { Value = (object?)input.PlateNumber?.Trim() ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("type", NpgsqlDbType.Varchar) { Value = (object?)input.BusType?.Trim() ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = (object?)input.Status ?? DBNull.Value });
        var rows = await ApiHost.ReadRows(command);
        return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
    }

    private static async Task<IResult> AddMaintenance(HttpRequest request, long id, MaintenanceInput input,
        NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var error = await AdminError(request, clients);
        if (error is not null) return error;
        if (id < 1 || input.StartsAt.Kind != DateTimeKind.Utc || input.EndsAt.Kind != DateTimeKind.Utc
            || input.EndsAt <= input.StartsAt || input.StartsAt < DateTime.UtcNow
            || input.EndsAt - input.StartsAt > TimeSpan.FromDays(30)
            || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 300)
            return Results.BadRequest(new { error = "Invalid maintenance interval" });
        await using var command = db.CreateCommand("""
            INSERT INTO maintenance_records(vehicle_id,starts_at,ends_at,reason)
            VALUES (@vehicle,@starts,@ends,@reason) RETURNING *
            """);
        command.Parameters.AddWithValue("vehicle", id);
        command.Parameters.AddWithValue("starts", input.StartsAt);
        command.Parameters.AddWithValue("ends", input.EndsAt);
        command.Parameters.AddWithValue("reason", input.Reason.Trim());
        try
        {
            var row = (await ApiHost.ReadRows(command))[0];
            return Results.Created($"/admin/vehicles/{id}/maintenance/{row["id"]}", row);
        }
        catch (PostgresException exception) when (exception.SqlState == "23P01")
        { return Results.Conflict(new { error = "Maintenance interval overlaps" }); }
    }

    private static async Task<IResult> UpdateSeat(HttpRequest request, long id, SeatUpdate input,
        NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var error = await AdminError(request, clients);
        if (error is not null) return error;
        if (id < 1 || (input.SeatCode is null && input.Floor is null && input.RowNo is null && input.ColNo is null)
            || input.SeatCode is { Length: > 20 } || input.SeatCode == ""
            || input.Floor is < 1 || input.RowNo is < 1 || input.ColNo is < 1)
            return Results.BadRequest(new { error = "Invalid seat layout update" });
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""
            UPDATE seat_layouts SET seat_code=COALESCE(@code,seat_code),floor=COALESCE(@floor,floor),
                row_no=COALESCE(@row,row_no),col_no=COALESCE(@col,col_no)
            WHERE id=@id RETURNING *
            """, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Varchar) { Value = (object?)input.SeatCode?.Trim() ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("floor", NpgsqlDbType.Smallint) { Value = (object?)input.Floor ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("row", NpgsqlDbType.Smallint) { Value = (object?)input.RowNo ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("col", NpgsqlDbType.Smallint) { Value = (object?)input.ColNo ?? DBNull.Value });
        var rows = await ApiHost.ReadRows(command);
        if (rows.Count == 0) return Results.NotFound();
        var vehicleId = long.Parse((string)rows[0]["vehicle_id"]!);
        await using var bump = new NpgsqlCommand("UPDATE vehicles SET version=version+1 WHERE id=@id", connection, transaction);
        bump.Parameters.AddWithValue("id", vehicleId);
        await bump.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        return Results.Ok(rows[0]);
    }

    private static async Task<IResult?> AdminError(HttpRequest request, IHttpClientFactory clients)
    {
        if (request.HttpContext.User.Identity?.IsAuthenticated != true) return Results.Challenge();
        if (!request.HttpContext.User.IsInRole("ADMIN")) return Results.Forbid();
        return await ServiceSessionValidation.IsActiveAsync(request, clients) ? null : Results.Challenge();
    }
    private static Metadata Key() => new() { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } };
}
