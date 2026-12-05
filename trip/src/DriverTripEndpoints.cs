using System.Security.Cryptography;
using System.Text;
using Bus.Api;
using BusBooking.Contracts.Dispatch.V1;
using Grpc.Core;
using Npgsql;

public static class DriverTripEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/driver/trips/{id:long}", Details);
        app.MapPost("/driver/trips/{id:long}/depart", (long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db,
            AssignmentQuery.AssignmentQueryClient assignments) => Transition(id, "DEPARTED", request, clients, db, assignments));
        app.MapPost("/driver/trips/{id:long}/complete", (long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db,
            AssignmentQuery.AssignmentQueryClient assignments) => Transition(id, "COMPLETED", request, clients, db, assignments));
        app.MapPost("/driver/trips/{id:long}/incidents", Incident);
        app.MapGet("/admin/trips/{id:long}/incidents", AdminIncidents);
    }

    private static async Task<(AssignmentSnapshot? Assignment, IResult? Error)> Assignment(long id, HttpRequest request,
        IHttpClientFactory clients, AssignmentQuery.AssignmentQueryClient assignments)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "DRIVER");
        if (error is not null) return (null, error);
        if (id < 1) return (null, Results.BadRequest());
        try
        {
            var assignment = await assignments.GetAssignmentSnapshotAsync(new() { TripId = id },
                new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } },
                deadline: DateTime.UtcNow.AddSeconds(3));
            if (assignment.DriverId != StaffAccess.AccountId(request)) return (null, Results.NotFound());
            var scopeError = await DriverOperatorScope.VerifyAsync(request, clients, assignment.OperatorId);
            return scopeError is null ? (assignment, null) : (null, scopeError);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound) { return (null, Results.NotFound()); }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded) { return (null, Results.StatusCode(503)); }
    }

    private static async Task<IResult> Details(long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db,
        AssignmentQuery.AssignmentQueryClient assignments)
    {
        var (assignment, error) = await Assignment(id, request, clients, assignments);
        if (error is not null) return error;
        await using var command = db.CreateCommand("""
            SELECT id,route_id,bus_id,departure_time,arrival_time,status,origin_city,destination_city,
                bus_plate,operator_id,version FROM trips WHERE id=@id AND operator_id=@operator
            """);
        command.Parameters.AddWithValue("id", id); command.Parameters.AddWithValue("operator", assignment!.OperatorId);
        var rows = await ApiHost.ReadRows(command);
        return rows.Count == 0 ? Results.NotFound() : Results.Ok(new { trip = rows[0], assignment });
    }

    private static async Task<IResult> Transition(long id, string target, HttpRequest request, IHttpClientFactory clients,
        NpgsqlDataSource db, AssignmentQuery.AssignmentQueryClient assignments)
    {
        var (assignment, error) = await Assignment(id, request, clients, assignments);
        if (error is not null) return error;
        if (assignment!.Status != "ACCEPTED") return Results.Conflict(new { error = "Assignment must be accepted" });
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""
            SELECT t.status,t.version,b.closed_at FROM trips t
            LEFT JOIN trip_boarding_barriers b ON b.trip_id=t.id
            WHERE t.id=@id AND t.operator_id=@operator FOR UPDATE OF t
            """, connection, transaction);
        command.Parameters.AddWithValue("id", id); command.Parameters.AddWithValue("operator", assignment.OperatorId);
        string status; long version; bool closed;
        await using (var reader = await command.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) return Results.NotFound();
            status = reader.GetString(0); version = reader.GetInt64(1); closed = !reader.IsDBNull(2);
        }
        if (status == target)
        {
            await using var prior = new NpgsqlCommand("SELECT actor_id FROM trip_driver_actions WHERE trip_id=@id AND action=@target", connection, transaction);
            prior.Parameters.AddWithValue("id", id); prior.Parameters.AddWithValue("target", target);
            var actor = await prior.ExecuteScalarAsync();
            return actor is long priorActor && priorActor == StaffAccess.AccountId(request)
                ? Results.Ok(new { id, status, version }) : Results.Conflict(new { error = "Trip already transitioned" });
        }
        if (target == "DEPARTED" && (status != "BOARDING" || !closed))
            return Results.Conflict(new { error = "Boarding must be closed before departure" });
        if (target == "COMPLETED" && status != "DEPARTED")
            return Results.Conflict(new { error = "Trip must depart before completion" });
        await using var update = new NpgsqlCommand("UPDATE trips SET status=@status,version=version+1 WHERE id=@id RETURNING version", connection, transaction);
        update.Parameters.AddWithValue("status", target); update.Parameters.AddWithValue("id", id);
        var nextVersion = (long)(await update.ExecuteScalarAsync())!;
        await using var action = new NpgsqlCommand("INSERT INTO trip_driver_actions(trip_id,action,actor_id) VALUES (@trip,@action,@actor)", connection, transaction);
        action.Parameters.AddWithValue("trip", id); action.Parameters.AddWithValue("action", target);
        action.Parameters.AddWithValue("actor", StaffAccess.AccountId(request)); await action.ExecuteNonQueryAsync();
        await OutboxInfrastructure.EnqueueAsync(connection, transaction, "trip", target == "DEPARTED" ? "trip.departed" : "trip.completed", id,
            new { trip_id = id, assignment_id = assignment.AssignmentId, driver_id = assignment.DriverId, version = nextVersion });
        await transaction.CommitAsync();
        return Results.Ok(new { id, status = target, version = nextVersion });
    }

    private static async Task<IResult> Incident(long id, IncidentInput input, HttpRequest request, IHttpClientFactory clients,
        NpgsqlDataSource db, AssignmentQuery.AssignmentQueryClient assignments)
    {
        var (assignment, error) = await Assignment(id, request, clients, assignments);
        if (error is not null) return error;
        if (assignment!.Status != "ACCEPTED") return Results.Conflict(new { error = "Assignment must be accepted" });
        if (!Guid.TryParse(request.Headers["Idempotency-Key"], out var key) || key == Guid.Empty ||
            string.IsNullOrWhiteSpace(input.Kind) || input.Kind.Length > 30 ||
            string.IsNullOrWhiteSpace(input.Description) || input.Description.Length > 1000)
            return Results.BadRequest(new { error = "Kind, description and Idempotency-Key UUID required" });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{id}|{input.Kind}|{input.Description}"))).ToLowerInvariant();
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO trip_incidents(trip_id,actor_id,kind,description,idempotency_key,request_hash)
            VALUES (@trip,@actor,@kind,@description,@key,@hash)
            ON CONFLICT(idempotency_key) DO NOTHING RETURNING id
            """, connection, transaction);
        command.Parameters.AddWithValue("trip", id); command.Parameters.AddWithValue("actor", StaffAccess.AccountId(request));
        command.Parameters.AddWithValue("kind", input.Kind); command.Parameters.AddWithValue("description", input.Description);
        command.Parameters.AddWithValue("key", key); command.Parameters.AddWithValue("hash", hash);
        var created = await command.ExecuteScalarAsync();
        if (created is long incidentId)
        {
            await OutboxInfrastructure.EnqueueAsync(connection, transaction, "trip", "trip.incident_reported", id,
                new { incident_id = incidentId, trip_id = id, actor_id = StaffAccess.AccountId(request), kind = input.Kind });
            await transaction.CommitAsync();
            return Results.Ok(new { id = incidentId, trip_id = id });
        }
        await using var previous = new NpgsqlCommand("SELECT id,trip_id,actor_id,request_hash FROM trip_incidents WHERE idempotency_key=@key", connection, transaction);
        previous.Parameters.AddWithValue("key", key);
        var rows = await ApiHost.ReadRows(previous);
        var row = rows[0];
        return row["request_hash"]?.ToString() == hash && row["trip_id"]?.ToString() == id.ToString() &&
            row["actor_id"]?.ToString() == StaffAccess.AccountId(request).ToString()
            ? Results.Ok(new { id = row["id"], trip_id = id }) : Results.Conflict(new { error = "Idempotency key reused" });
    }

    private static async Task<IResult> AdminIncidents(long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (error is not null) return error;
        await using var command = db.CreateCommand("SELECT id,trip_id,actor_id,kind,description,reported_at FROM trip_incidents WHERE trip_id=@id ORDER BY id");
        command.Parameters.AddWithValue("id", id);
        return Results.Ok(await ApiHost.ReadRows(command));
    }
}

public sealed record IncidentInput(string Kind, string Description);
