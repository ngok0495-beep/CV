using Bus.Api;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Npgsql;

public static class TrackingEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/tracking/trips/{id:long}/latest", Latest);
        app.MapGet("/api/tracking/trips/{id:long}/progress", Progress);
        app.MapGet("/api/tracking/trips/{id:long}/history", History);
        app.MapGet("/api/tracking/trips/{id:long}/actions", Actions);
        foreach (var action in new[] { "start", "pause", "resume", "stop" })
            app.MapPost($"/api/tracking/trips/{{id:long}}/{action}", (long id, HttpRequest request,
                NpgsqlDataSource db, IHttpClientFactory clients, TripQuery.TripQueryClient trips,
                TrackingRouteProvider routes, TrackingAccess access) => Control(id, action, request, db, clients, trips, routes, access));
    }

    private static async Task<IResult> Latest(long id, HttpRequest request, NpgsqlDataSource db, TrackingAccess access)
    {
        var error = await access.CheckAsync(id, request); if (error is not null) return error;
        await TrackingAudit.LogAsync(db, request, id, "VIEW_LATEST");
        await using var command = db.CreateCommand("""
            SELECT l.trip_id,l.sequence,l.latitude,l.longitude,l.simulated_at,s.progress_percent,s.status,
                s.route_distance_meters,s.route_source,s.waypoint_count
            FROM vehicle_locations l JOIN tracking_sessions s USING(trip_id)
            WHERE l.trip_id=@id ORDER BY l.sequence DESC LIMIT 1
            """);
        command.Parameters.AddWithValue("id", id);
        var rows = await ApiHost.ReadRows(command);
        if (rows.Count == 0) return Results.NotFound();
        var row = rows[0];
        return Results.Ok(new { tripId = id, sequence = row["sequence"], latitude = row["latitude"], longitude = row["longitude"],
            simulatedAt = row["simulated_at"], progressPercent = row["progress_percent"], status = row["status"],
            routeDistanceMeters = row["route_distance_meters"],
            distanceTraveledMeters = (int)Math.Round((int)row["route_distance_meters"]! * Convert.ToInt32(row["sequence"]) / Convert.ToDouble(row["waypoint_count"])),
            routeSource = row["route_source"],
            stale = DateTime.UtcNow - ((DateTime)row["simulated_at"]!).ToUniversalTime() > TimeSpan.FromSeconds(10), isSimulated = true });
    }

    private static async Task<IResult> Progress(long id, HttpRequest request, NpgsqlDataSource db, TrackingAccess access)
    {
        var error = await access.CheckAsync(id, request); if (error is not null) return error;
        await TrackingAudit.LogAsync(db, request, id, "VIEW_PROGRESS");
        await using var command = db.CreateCommand("SELECT trip_id,status,current_sequence,progress_percent,updated_at,route_distance_meters,route_source,waypoint_count FROM tracking_sessions WHERE trip_id=@id");
        command.Parameters.AddWithValue("id", id);
        var rows = await ApiHost.ReadRows(command);
        return rows.Count == 0 ? Results.NotFound() : Results.Ok(new { tripId = id, status = rows[0]["status"],
            sequence = rows[0]["current_sequence"], progressPercent = rows[0]["progress_percent"],
            updatedAt = rows[0]["updated_at"], routeDistanceMeters = rows[0]["route_distance_meters"],
            distanceTraveledMeters = (int)Math.Round((int)rows[0]["route_distance_meters"]! * Convert.ToInt32(rows[0]["current_sequence"]) / Convert.ToDouble(rows[0]["waypoint_count"])),
            routeSource = rows[0]["route_source"], estimatedArrival = (DateTime?)null, isSimulated = true });
    }

    private static async Task<IResult> History(long id, HttpRequest request, NpgsqlDataSource db, TrackingAccess access)
    {
        var error = await access.CheckAsync(id, request, history: true); if (error is not null) return error;
        await TrackingAudit.LogAsync(db, request, id, "VIEW_HISTORY");
        if (!int.TryParse(request.Query["after"].FirstOrDefault() ?? "0", out var after) || after < 0) return Results.BadRequest();
        await using var command = db.CreateCommand("SELECT sequence,latitude,longitude,simulated_at FROM vehicle_locations WHERE trip_id=@id AND sequence>@after ORDER BY sequence LIMIT 50");
        command.Parameters.AddWithValue("id", id); command.Parameters.AddWithValue("after", after);
        return Results.Ok(new { tripId = id, items = await ApiHost.ReadRows(command), isSimulated = true });
    }

    private static async Task<IResult> Actions(long id, HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (error is not null) return error;
        await using var command = db.CreateCommand("SELECT actor_id,actor_role,action,created_at FROM tracking_actions WHERE trip_id=@id ORDER BY id DESC LIMIT 100");
        command.Parameters.AddWithValue("id", id);
        return Results.Ok(await ApiHost.ReadRows(command));
    }

    private static async Task<IResult> Control(long id, string action, HttpRequest request, NpgsqlDataSource db,
        IHttpClientFactory clients, TripQuery.TripQueryClient trips, TrackingRouteProvider routes, TrackingAccess access)
    {
        IResult? error;
        if (action is "pause" or "resume")
        {
            if (request.HttpContext.User.Identity?.IsAuthenticated != true) return Results.Challenge();
            if (!request.HttpContext.User.IsInRole("DRIVER")) return Results.Forbid();
            error = await access.CheckAsync(id, request);
        }
        else error = await StaffAccess.RequireAsync(request, clients, "ADMIN");
        if (error is not null) return error;
        AssignmentTripSnapshot snapshot;
        try { snapshot = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = id },
            new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } }, deadline: DateTime.UtcNow.AddSeconds(3)); }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound) { return Results.NotFound(); }
        catch (RpcException) { return Results.StatusCode(503); }
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var query = new NpgsqlCommand("SELECT status,current_sequence,version FROM tracking_sessions WHERE trip_id=@id FOR UPDATE", connection, transaction);
        query.Parameters.AddWithValue("id", id);
        string? status = null; int sequence = 0; long version = 0;
        await using (var reader = await query.ExecuteReaderAsync())
            if (await reader.ReadAsync()) { status = reader.GetString(0); sequence = reader.GetInt32(1); version = reader.GetInt64(2); }
        if (action == "start")
        {
            if (snapshot.Status != "DEPARTED" || status == "ENDED") return Results.Conflict(new { error = "Trip is not running or simulation ended" });
            if (status == "PAUSED") return Results.Conflict(new { error = "Resume the paused simulation" });
            if (status is null) { await TrackingInbox.StartAsync(connection, transaction, snapshot, routes); version = 1; }
        }
        else
        {
            if (status is null) return Results.NotFound();
            if (action == "resume" && snapshot.Status != "DEPARTED") return Results.Conflict(new { error = "Trip is not running" });
            var next = action switch { "pause" => "PAUSED", "resume" => "ACTIVE", _ => "ENDED" };
            if (status != next)
            {
                if ((action == "pause" && status != "ACTIVE") || (action == "resume" && status != "PAUSED") || status == "ENDED")
                    return Results.Conflict(new { error = "Invalid simulation transition" });
                await using var update = new NpgsqlCommand("""
                    UPDATE tracking_sessions SET status=@status,version=version+1,updated_at=now(),
                    next_tick_at=CASE WHEN @status='ACTIVE' THEN now()+@interval ELSE NULL END,
                    ended_at=CASE WHEN @status='ENDED' THEN now() ELSE NULL END WHERE trip_id=@id
                    """, connection, transaction);
                update.Parameters.AddWithValue("id", id); update.Parameters.AddWithValue("status", next);
                update.Parameters.AddWithValue("interval", TimeSpan.FromSeconds(SimulationWorker.IntervalSeconds));
                await update.ExecuteNonQueryAsync(); version++;
            }
        }
        await using var audit = new NpgsqlCommand("INSERT INTO tracking_actions(trip_id,actor_id,actor_role,action) VALUES (@trip,@actor,@role,@action)", connection, transaction);
        audit.Parameters.AddWithValue("trip", id); audit.Parameters.AddWithValue("actor", StaffAccess.AccountId(request));
        audit.Parameters.AddWithValue("role", TrackingAudit.Role(request));
        audit.Parameters.AddWithValue("action", action); await audit.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        return Results.Ok(new { tripId = id, status = action switch { "start" or "resume" => "ACTIVE", "pause" => "PAUSED", _ => "ENDED" }, sequence, version, isSimulated = true });
    }
}
