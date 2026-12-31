using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bus.Api;
using BusBooking.Contracts.Catalog.V1;
using BusBooking.Contracts.Fleet.V1;
using Grpc.Core;
using Npgsql;
using NpgsqlTypes;

public static class TripEndpoints
{
    public sealed record CreateTripInput(
        [property: JsonPropertyName("route_id")] long RouteId,
        [property: JsonPropertyName("bus_id")] long BusId,
        [property: JsonPropertyName("departure_time")] DateTimeOffset DepartureTime,
        [property: JsonPropertyName("base_price")] decimal BasePrice);

    public static void Map(WebApplication app)
    {
        app.MapPost("/admin/trips", CreateTrip);
        app.MapGet("/admin/trips", AdminList);
        app.MapGet("/trips/search", Search);
        app.MapGet("/trips/locations", Locations);
        app.MapGet("/trips/{id:long}/seats", GetSeats);
    }

    private static async Task<IResult> AdminList(HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (denied is not null) return denied;
        if (!int.TryParse(request.Query["limit"].FirstOrDefault() ?? "100", out var limit) || limit is < 1 or > 200
            || !int.TryParse(request.Query["offset"].FirstOrDefault() ?? "0", out var offset) || offset < 0)
            return Results.BadRequest();
        await using var command = db.CreateCommand("""
            SELECT t.id,t.route_id,t.bus_id,t.operator_id,t.origin_city,t.destination_city,
                   t.departure_time,t.arrival_time,t.base_price,t.status,
                   a.driver_id,a.status AS assignment_status
            FROM trips t LEFT JOIN trip_assignment_snapshots a ON a.trip_id=t.id
            WHERE t.departure_time>now()-interval '1 day'
            ORDER BY t.departure_time,t.id LIMIT @limit OFFSET @offset
            """);
        command.Parameters.AddWithValue("limit", limit); command.Parameters.AddWithValue("offset", offset);
        return Results.Ok(await ApiHost.ReadRows(command));
    }

    private static async Task<IResult> CreateTrip(HttpRequest request, CreateTripInput input,
        NpgsqlDataSource db, RouteQuery.RouteQueryClient catalog, VehicleQuery.VehicleQueryClient fleet,
        IHttpClientFactory clients)
    {
        var accessError = await StaffAccess.RequireAsync(request, clients, "ADMIN");
        if (accessError is not null) return accessError;
        if (input.RouteId < 1 || input.BusId < 1 || input.DepartureTime.ToUniversalTime() < DateTimeOffset.UtcNow.AddMinutes(5)
            || input.BasePrice <= 0 || input.BasePrice > 9999999999m || decimal.Truncate(input.BasePrice) != input.BasePrice)
            return Results.BadRequest(new { error = "Invalid trip" });

        var key = Environment.GetEnvironmentVariable("INTERNAL_API_KEY")!;
        var metadata = new Metadata { { "x-api-key", key } };
        RouteSnapshot route;
        VehicleSnapshot bus;
        DateTimeOffset departure;
        DateTimeOffset arrival;
        try
        {
            route = await catalog.GetRouteSnapshotAsync(new GetRouteSnapshotRequest { RouteId = input.RouteId.ToString(CultureInfo.InvariantCulture) },
                metadata, deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: request.HttpContext.RequestAborted);
            departure = input.DepartureTime.ToUniversalTime();
            arrival = departure.AddMinutes(route.DurationMinutes);
            if (arrival <= departure || arrival > departure.AddDays(7))
                return Results.Conflict(new { error = "Invalid route duration" });
            bus = await fleet.GetVehicleSnapshotAsync(new GetVehicleSnapshotRequest
            {
                VehicleId = input.BusId, DepartureAtUtc = departure.ToString("O", CultureInfo.InvariantCulture),
                ArrivalAtUtc = arrival.ToString("O", CultureInfo.InvariantCulture)
            },
                metadata, deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: request.HttpContext.RequestAborted);
        }
        catch (RpcException error) when (error.StatusCode is StatusCode.NotFound or StatusCode.FailedPrecondition)
        { return Results.Conflict(new { error = "Route or vehicle snapshot unavailable" }); }
        catch (RpcException error) when (error.StatusCode == StatusCode.InvalidArgument)
        { return Results.BadRequest(new { error = "Invalid catalog reference" }); }
        catch (RpcException error) when (error.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
        { return Results.StatusCode(503); }

        if (bus.Seats.Count == 0 || bus.TotalSeats != bus.Seats.Count
            || bus.Seats.Select(seat => seat.SeatCode).Distinct(StringComparer.Ordinal).Count() != bus.Seats.Count)
            return Results.Conflict(new { error = "Bus is inactive or seat layout is incomplete" });

        var distance = decimal.Parse(route.DistanceKm, CultureInfo.InvariantCulture);

        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var insert = new NpgsqlCommand("""
            INSERT INTO trips(route_id, bus_id, departure_time, arrival_time, base_price, status,
                origin_station_id, destination_station_id, origin_city, destination_city,
                distance_km, duration_min, route_version, operator_id, bus_plate, bus_version, snapshot_at)
            VALUES (@route, @bus, @departure, @arrival, @price, 'SCHEDULED',
                @origin_id, @destination_id, @origin_city, @destination_city,
                @distance, @duration, @route_version, @operator_id, @plate, @bus_version, now())
            RETURNING *
            """, connection, transaction);
        insert.Parameters.AddWithValue("route", input.RouteId);
        insert.Parameters.AddWithValue("bus", input.BusId);
        insert.Parameters.AddWithValue("departure", departure);
        insert.Parameters.AddWithValue("arrival", arrival);
        insert.Parameters.AddWithValue("price", input.BasePrice);
        insert.Parameters.AddWithValue("origin_id", long.Parse(route.OriginStationId, CultureInfo.InvariantCulture));
        insert.Parameters.AddWithValue("destination_id", long.Parse(route.DestinationStationId, CultureInfo.InvariantCulture));
        insert.Parameters.AddWithValue("origin_city", route.OriginCity);
        insert.Parameters.AddWithValue("destination_city", route.DestinationCity);
        insert.Parameters.AddWithValue("distance", distance);
        insert.Parameters.AddWithValue("duration", route.DurationMinutes);
        insert.Parameters.AddWithValue("route_version", route.Version);
        insert.Parameters.AddWithValue("operator_id", bus.OperatorId);
        insert.Parameters.AddWithValue("plate", bus.PlateNumber);
        insert.Parameters.AddWithValue("bus_version", bus.Version);
        Dictionary<string, object?> row;
        try { row = (await ApiHost.ReadRows(insert))[0]; }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.ExclusionViolation)
        { return Results.Conflict(new { error = "Bus schedule overlaps an existing trip" }); }
        var tripId = long.Parse((string)row["id"]!, CultureInfo.InvariantCulture);
        await using (var insertSeats = new NpgsqlCommand("""
            INSERT INTO trip_seats(trip_id, seat_code, price, status)
            SELECT @trip, seat.code, @price, 'AVAILABLE'
            FROM unnest(@codes) AS seat(code)
            """, connection, transaction))
        {
            insertSeats.Parameters.AddWithValue("trip", tripId);
            insertSeats.Parameters.AddWithValue("codes", bus.Seats.Select(seat => seat.SeatCode).ToArray());
            insertSeats.Parameters.AddWithValue("price", input.BasePrice);
            await insertSeats.ExecuteNonQueryAsync();
        }
        await OutboxInfrastructure.EnqueueAsync(connection, transaction, "trip", "trips.upserted", tripId, row);
        await transaction.CommitAsync();
        row["available_seats"] = bus.Seats.Count;
        return Results.Created($"/trips/{tripId}", row);
    }

    private static async Task<IResult> Locations(NpgsqlDataSource db, TripLocationsCache cache)
    {
        var cached = await cache.GetAsync();
        if (cached is not null) return Results.Content(cached, "application/json");
        await using var command = db.CreateCommand("""
            SELECT origin_city, destination_city, min(departure_time) AS next_departure,
                   count(*)::integer AS trip_count
            FROM trips
            WHERE status='SCHEDULED' AND departure_time > now() + interval '40 minutes'
              AND (NOT @assignment_required OR EXISTS (SELECT 1 FROM trip_assignment_snapshots a
                          WHERE a.trip_id=trips.id AND a.status='ACCEPTED'
                            AND a.vehicle_id=trips.bus_id AND a.operator_id=trips.operator_id))
              AND origin_city IS NOT NULL AND destination_city IS NOT NULL
            GROUP BY origin_city, destination_city
            ORDER BY next_departure LIMIT 100
            """);
        command.Parameters.AddWithValue("assignment_required", TripSalePolicy.RequiresAcceptedAssignment);
        var json = JsonSerializer.Serialize(await ApiHost.ReadRows(command));
        await cache.SetAsync(json);
        return Results.Content(json, "application/json");
    }

    private static async Task<IResult> Search(HttpRequest request, NpgsqlDataSource db)
    {
        var from = request.Query["from"].ToString().Trim();
        var to = request.Query["to"].ToString().Trim();
        var dateText = request.Query["date"].ToString();
        var passengers = 1;
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to) || from.Length > 120 || to.Length > 120
            || !DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || (request.Query.ContainsKey("passengers") && !int.TryParse(request.Query["passengers"], out passengers))
            || passengers is < 1 or > 4)
            return Results.BadRequest(new { error = "Invalid search criteria" });
        var start = TripSalePolicy.VietnamDayStartUtc(date);
        await using var command = db.CreateCommand("""
            SELECT t.id, t.route_id, t.bus_id, t.origin_city, t.destination_city,
                t.departure_time, t.arrival_time, t.base_price, t.route_version, t.bus_version,
                availability.available_seats
            FROM trips t
            LEFT JOIN trip_assignment_snapshots a ON a.trip_id=t.id AND a.status='ACCEPTED'
                AND a.vehicle_id=t.bus_id AND a.operator_id=t.operator_id
            JOIN LATERAL (
                SELECT count(*)::integer AS available_seats
                FROM trip_seats s WHERE s.trip_id = t.id AND s.status = 'AVAILABLE'
            ) availability ON availability.available_seats >= @passengers
            WHERE t.status = 'SCHEDULED' AND t.departure_time > now() + interval '40 minutes'
              AND (NOT @assignment_required OR a.trip_id IS NOT NULL)
              AND lower(t.origin_city) = lower(@origin)
              AND lower(t.destination_city) = lower(@destination)
              AND t.departure_time >= @start AND t.departure_time < @end
            ORDER BY t.departure_time, t.id LIMIT 50
            """);
        command.Parameters.AddWithValue("origin", from);
        command.Parameters.AddWithValue("destination", to);
        command.Parameters.AddWithValue("start", start);
        command.Parameters.AddWithValue("end", start.AddDays(1));
        command.Parameters.AddWithValue("passengers", passengers);
        command.Parameters.AddWithValue("assignment_required", TripSalePolicy.RequiresAcceptedAssignment);
        return Results.Ok(await ApiHost.ReadRows(command));
    }

    private static async Task<IResult> GetSeats(long id, NpgsqlDataSource db)
    {
        if (id < 1) return Results.BadRequest(new { error = "Invalid trip id" });
        await using var trip = db.CreateCommand("""
            SELECT 1 FROM trips t WHERE t.id=@id AND t.status='SCHEDULED'
              AND t.departure_time>now()+interval '40 minutes'
              AND (NOT @assignment_required OR EXISTS (SELECT 1 FROM trip_assignment_snapshots a
                          WHERE a.trip_id=t.id AND a.status='ACCEPTED'
                            AND a.vehicle_id=t.bus_id AND a.operator_id=t.operator_id))
            """);
        trip.Parameters.AddWithValue("id", id);
        trip.Parameters.AddWithValue("assignment_required", TripSalePolicy.RequiresAcceptedAssignment);
        if (await trip.ExecuteScalarAsync() is null) return Results.NotFound();
        await using var command = db.CreateCommand("SELECT seat_code, price, status FROM trip_seats WHERE trip_id = @id ORDER BY seat_code");
        command.Parameters.AddWithValue("id", id);
        return Results.Ok(await ApiHost.ReadRows(command));
    }
}
