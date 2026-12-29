using System.Text.Json.Serialization;
using Bus.Api;
using Npgsql;
using NpgsqlTypes;

public static class CatalogAdminEndpoints
{
    public sealed record OperatorInput(string? Name, string? Phone);
    public sealed record OperatorUpdate(string? Name, string? Phone, string? Status);
    public sealed record StationInput(string? Name, string? City, string? Address);
    public sealed record RouteInput(
        [property: JsonPropertyName("origin_station_id")] long OriginStationId,
        [property: JsonPropertyName("destination_station_id")] long DestinationStationId,
        [property: JsonPropertyName("distance_km")] decimal DistanceKm,
        [property: JsonPropertyName("duration_min")] int DurationMin);
    public sealed record RouteUpdate(
        [property: JsonPropertyName("distance_km")] decimal? DistanceKm,
        [property: JsonPropertyName("duration_min")] int? DurationMin,
        [property: JsonPropertyName("is_active")] bool? IsActive);

    public static void Map(WebApplication app)
    {
        app.MapPost("/admin/operators", async Task<IResult> (HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients, OperatorInput input) =>
        {
            var error = await AdminError(request, clients);
            if (error is not null) return error;
            if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 200 || input.Phone?.Length > 30)
                return Results.BadRequest(new { error = "Invalid operator" });
            await using var command = db.CreateCommand("INSERT INTO operators(name, phone) VALUES (@name, @phone) RETURNING *");
            command.Parameters.AddWithValue("name", input.Name.Trim());
            command.Parameters.Add(new NpgsqlParameter("phone", NpgsqlDbType.Varchar) { Value = (object?)input.Phone?.Trim() ?? DBNull.Value });
            var row = (await ApiHost.ReadRows(command))[0];
            return Results.Created($"/operators/{row["id"]}", row);
        });

        app.MapPatch("/admin/operators/{id:long}", async Task<IResult> (long id, HttpRequest request,
            NpgsqlDataSource db, IHttpClientFactory clients, OperatorUpdate input) =>
        {
            var error = await AdminError(request, clients); if (error is not null) return error;
            if (id < 1 || (input.Name is null && input.Phone is null && input.Status is null)
                || input.Name is { Length: 0 or > 200 } || input.Phone is { Length: > 30 }
                || input.Status is not null and not ("ACTIVE" or "INACTIVE")) return Results.BadRequest();
            await using var command = db.CreateCommand("""
                UPDATE operators SET name=COALESCE(@name,name),phone=COALESCE(@phone,phone),
                    status=COALESCE(@status,status) WHERE id=@id RETURNING *
                """);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Varchar) { Value = (object?)input.Name?.Trim() ?? DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("phone", NpgsqlDbType.Varchar) { Value = (object?)input.Phone?.Trim() ?? DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = (object?)input.Status ?? DBNull.Value });
            var rows = await ApiHost.ReadRows(command);
            return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
        });

        app.MapPost("/admin/stations", async Task<IResult> (HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients, StationInput input) =>
        {
            var error = await AdminError(request, clients);
            if (error is not null) return error;
            if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 200
                || string.IsNullOrWhiteSpace(input.City) || input.City.Trim().Length > 120
                || string.IsNullOrWhiteSpace(input.Address))
                return Results.BadRequest(new { error = "Invalid station" });
            await using var command = db.CreateCommand("INSERT INTO stations(name, city, address) VALUES (@name, @city, @address) RETURNING *");
            command.Parameters.AddWithValue("name", input.Name.Trim());
            command.Parameters.AddWithValue("city", input.City.Trim());
            command.Parameters.AddWithValue("address", input.Address.Trim());
            var row = (await ApiHost.ReadRows(command))[0];
            return Results.Created($"/stations/{row["id"]}", row);
        });

        app.MapPost("/admin/routes", async Task<IResult> (HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients, RouteInput input) =>
        {
            var error = await AdminError(request, clients);
            if (error is not null) return error;
            if (input.OriginStationId < 1 || input.DestinationStationId < 1 || input.OriginStationId == input.DestinationStationId
                || input.DistanceKm <= 0 || input.DistanceKm > 9999999 || input.DurationMin <= 0 || input.DurationMin > 10080)
                return Results.BadRequest(new { error = "Invalid route" });
            await using var connection = await db.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand("""
                INSERT INTO routes(origin_station_id, destination_station_id, distance_km, duration_min)
                VALUES (@origin, @destination, @distance, @duration) RETURNING *
                """, connection, transaction);
            command.Parameters.AddWithValue("origin", input.OriginStationId);
            command.Parameters.AddWithValue("destination", input.DestinationStationId);
            command.Parameters.AddWithValue("distance", input.DistanceKm);
            command.Parameters.AddWithValue("duration", input.DurationMin);
            var row = (await ApiHost.ReadRows(command))[0];
            var id = Convert.ToInt64(row["id"]);
            await OutboxInfrastructure.EnqueueAsync(connection, transaction, "catalog", "routes.upserted", id, row);
            await transaction.CommitAsync();
            return Results.Created($"/routes/{id}", row);
        });

        app.MapPatch("/admin/routes/{id:long}", async Task<IResult> (HttpRequest request, long id, NpgsqlDataSource db, IHttpClientFactory clients, RouteUpdate input) =>
        {
            var error = await AdminError(request, clients);
            if (error is not null) return error;
            if (id < 1 || (input.DistanceKm is null && input.DurationMin is null && input.IsActive is null)
                || input.DistanceKm is <= 0 or > 9999999 || input.DurationMin is <= 0 or > 10080)
                return Results.BadRequest(new { error = "Invalid route update" });
            await using var connection = await db.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand("""
                UPDATE routes SET distance_km = COALESCE(@distance, distance_km),
                    duration_min = COALESCE(@duration, duration_min), is_active = COALESCE(@active, is_active)
                WHERE id = @id RETURNING *
                """, connection, transaction);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.Add(new NpgsqlParameter("distance", NpgsqlDbType.Numeric) { Value = (object?)input.DistanceKm ?? DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("duration", NpgsqlDbType.Integer) { Value = (object?)input.DurationMin ?? DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("active", NpgsqlDbType.Boolean) { Value = (object?)input.IsActive ?? DBNull.Value });
            var rows = await ApiHost.ReadRows(command);
            if (rows.Count == 0) return Results.NotFound();
            await OutboxInfrastructure.EnqueueAsync(connection, transaction, "catalog", "routes.upserted", id, rows[0]);
            await transaction.CommitAsync();
            return Results.Ok(rows[0]);
        });
    }

    private static async Task<IResult?> AdminError(HttpRequest request, IHttpClientFactory clients)
    {
        return await StaffAccess.RequireAsync(request, clients, "ADMIN");
    }
}
