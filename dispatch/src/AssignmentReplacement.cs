using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Bus.Api;
using BusBooking.Contracts.Driver.V1;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Npgsql;

public static class AssignmentReplacement
{
    public sealed record Input([property: JsonPropertyName("driver_id")] long DriverId);

    public static void Map(WebApplication app) =>
        app.MapPost("/admin/trips/{id:long}/assignment/replace", Replace);

    private static async Task<IResult> Replace(long id, Input input, HttpRequest request, NpgsqlDataSource db,
        IHttpClientFactory clients, TripQuery.TripQueryClient trips, DriverEligibility.DriverEligibilityClient drivers)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (denied is not null) return denied;
        if (id < 1 || input.DriverId < 1 || !Guid.TryParse(request.Headers["Idempotency-Key"], out var key) || key == Guid.Empty)
            return Results.BadRequest();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"replace|{id}|{input.DriverId}"))).ToLowerInvariant();
        await using (var prior = db.CreateCommand("SELECT * FROM trip_assignments WHERE idempotency_key=@key"))
        {
            prior.Parameters.AddWithValue("key", key);
            var existing = await ApiHost.ReadRows(prior);
            if (existing.Count > 0) return existing[0]["request_hash"]?.ToString() == hash
                ? Results.Ok(existing[0]) : Results.Conflict(new { error = "Idempotency key reused" });
        }
        AssignmentTripSnapshot trip;
        DriverEligibilityReply driver;
        try
        {
            var metadata = new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } };
            trip = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = id }, metadata,
                deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: request.HttpContext.RequestAborted);
            if (trip.Status != "SCHEDULED") return Results.Conflict(new { error = "Trip is not scheduled" });
            driver = await drivers.GetDriverEligibilityAsync(new()
            {
                DriverId = input.DriverId, DepartureAtUtc = trip.DepartureAtUtc, ArrivalAtUtc = trip.ArrivalAtUtc
            }, metadata, deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: request.HttpContext.RequestAborted);
        }
        catch (RpcException error) when (error.StatusCode is StatusCode.NotFound or StatusCode.FailedPrecondition)
        { return Results.Conflict(new { error = "Trip or replacement driver unavailable" }); }
        catch (RpcException error) when (error.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
        { return Results.StatusCode(503); }
        if (!driver.Eligible || driver.OperatorId != trip.OperatorId) return Results.Conflict(new { error = "Driver is not eligible for this operator and time" });
        var start = DateTime.Parse(trip.DepartureAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        var end = DateTime.Parse(trip.ArrivalAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        if (start <= DateTime.UtcNow || end <= start) return Results.Conflict(new { error = "Trip departure is too close" });
        try
        {
            await using var connection = await db.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using var current = new NpgsqlCommand("""
                SELECT id,driver_id,vehicle_id,status FROM trip_assignments
                WHERE trip_id=@trip AND status IN ('ASSIGNED','ACCEPTED') FOR UPDATE
                """, connection, transaction);
            current.Parameters.AddWithValue("trip", id);
            var rows = await ApiHost.ReadRows(current);
            if (rows.Count == 0) return Results.Conflict(new { error = "No active assignment to replace" });
            var old = rows[0];
            var oldId = long.Parse(old["id"]!.ToString()!, CultureInfo.InvariantCulture);
            var oldDriver = long.Parse(old["driver_id"]!.ToString()!, CultureInfo.InvariantCulture);
            if (oldDriver == input.DriverId) return Results.Conflict(new { error = "Select another driver" });
            if (long.Parse(old["vehicle_id"]!.ToString()!, CultureInfo.InvariantCulture) != trip.VehicleId)
                return Results.Conflict(new { error = "Trip vehicle changed" });
            await using (var cancel = new NpgsqlCommand("UPDATE trip_assignments SET status='CANCELLED' WHERE id=@id", connection, transaction))
            { cancel.Parameters.AddWithValue("id", oldId); await cancel.ExecuteNonQueryAsync(); }
            await using (var release = new NpgsqlCommand("UPDATE resource_reservations SET active=false WHERE assignment_id=@id AND active", connection, transaction))
            { release.Parameters.AddWithValue("id", oldId); await release.ExecuteNonQueryAsync(); }
            await using (var history = new NpgsqlCommand("INSERT INTO assignment_history(assignment_id,from_status,to_status,actor_id) VALUES (@id,@from,'CANCELLED',@actor)", connection, transaction))
            {
                history.Parameters.AddWithValue("id", oldId);
                history.Parameters.AddWithValue("from", old["status"]!.ToString()!);
                history.Parameters.AddWithValue("actor", StaffAccess.AccountId(request));
                await history.ExecuteNonQueryAsync();
            }
            await OutboxInfrastructure.EnqueueAsync(connection, transaction, "dispatch", "assignment.cancelled", oldId,
                new { assignment_id = oldId, trip_id = id, driver_id = oldDriver, vehicle_id = trip.VehicleId,
                    operator_id = trip.OperatorId, status = "CANCELLED" });
            await using var insert = new NpgsqlCommand("""
                INSERT INTO trip_assignments(trip_id,operator_id,vehicle_id,driver_id,starts_at,ends_at,idempotency_key,request_hash)
                VALUES (@trip,@operator,@vehicle,@driver,@start,@end,@key,@hash) RETURNING *
                """, connection, transaction);
            insert.Parameters.AddWithValue("trip", id); insert.Parameters.AddWithValue("operator", trip.OperatorId);
            insert.Parameters.AddWithValue("vehicle", trip.VehicleId); insert.Parameters.AddWithValue("driver", input.DriverId);
            insert.Parameters.AddWithValue("start", start); insert.Parameters.AddWithValue("end", end);
            insert.Parameters.AddWithValue("key", key); insert.Parameters.AddWithValue("hash", hash);
            var created = (await ApiHost.ReadRows(insert))[0];
            var newId = long.Parse(created["id"]!.ToString()!, CultureInfo.InvariantCulture);
            foreach (var resource in new[] { (Type: "DRIVER", Id: input.DriverId), (Type: "VEHICLE", Id: trip.VehicleId) })
            {
                await using var reserve = new NpgsqlCommand("""
                    INSERT INTO resource_reservations(assignment_id,resource_type,resource_id,starts_at,ends_at)
                    VALUES (@assignment,@type,@id,@start,@end)
                    """, connection, transaction);
                reserve.Parameters.AddWithValue("assignment", newId); reserve.Parameters.AddWithValue("type", resource.Type);
                reserve.Parameters.AddWithValue("id", resource.Id); reserve.Parameters.AddWithValue("start", start);
                reserve.Parameters.AddWithValue("end", end); await reserve.ExecuteNonQueryAsync();
            }
            await using (var history = new NpgsqlCommand("INSERT INTO assignment_history(assignment_id,to_status,actor_id) VALUES (@id,'ASSIGNED',@actor)", connection, transaction))
            {
                history.Parameters.AddWithValue("id", newId); history.Parameters.AddWithValue("actor", StaffAccess.AccountId(request));
                await history.ExecuteNonQueryAsync();
            }
            await OutboxInfrastructure.EnqueueAsync(connection, transaction, "dispatch", "assignment.created", newId,
                new { assignment_id = newId, trip_id = id, driver_id = input.DriverId, vehicle_id = trip.VehicleId,
                    operator_id = trip.OperatorId });
            await transaction.CommitAsync();
            return Results.Created($"/admin/trips/{id}/assignment", created);
        }
        catch (PostgresException error) when (error.SqlState is "23505" or "23P01" or "40P01")
        { return Results.Conflict(new { error = "Replacement driver or vehicle is already reserved" }); }
    }
}
