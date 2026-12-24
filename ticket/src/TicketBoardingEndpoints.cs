using Bus.Api;
using BusBooking.Contracts.Dispatch.V1;
using BusBooking.Contracts.Trip.V1;
using System.Globalization;
using Grpc.Core;
using Npgsql;

public static class TicketBoardingEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/driver/trips/{id:long}/manifest", Manifest);
        app.MapPost("/admin/trips/{id:long}/boarding/open", (long id, HttpRequest request, IHttpClientFactory clients,
            NpgsqlDataSource db, TripQuery.TripQueryClient trips) => ChangeBoarding(id, false, false, request, clients, db, trips));
        app.MapPost("/admin/trips/{id:long}/boarding/close", (long id, HttpRequest request, IHttpClientFactory clients,
            NpgsqlDataSource db, TripQuery.TripQueryClient trips) => ChangeBoarding(id, true, false, request, clients, db, trips));
        app.MapPost("/employee/trips/{id:long}/boarding/open", (long id, HttpRequest request, IHttpClientFactory clients,
            NpgsqlDataSource db, TripQuery.TripQueryClient trips) => ChangeBoarding(id, false, true, request, clients, db, trips));
        app.MapPost("/employee/trips/{id:long}/boarding/close", (long id, HttpRequest request, IHttpClientFactory clients,
            NpgsqlDataSource db, TripQuery.TripQueryClient trips) => ChangeBoarding(id, true, true, request, clients, db, trips));
    }

    private static async Task<IResult> Manifest(long id, HttpRequest request, IHttpClientFactory clients,
        NpgsqlDataSource db, AssignmentQuery.AssignmentQueryClient assignments)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "DRIVER"); if (error is not null) return error;
        if (id < 1) return Results.BadRequest();
        AssignmentSnapshot assignment;
        try
        {
            assignment = await assignments.GetAssignmentSnapshotAsync(new() { TripId = id },
                new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } },
                deadline: DateTime.UtcNow.AddSeconds(3));
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound) { return Results.NotFound(); }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.DeadlineExceeded or StatusCode.Unavailable) { return Results.StatusCode(503); }
        if (assignment.DriverId != StaffAccess.AccountId(request)) return Results.NotFound();
        var scopeError = await DriverOperatorScope.VerifyAsync(request, clients, assignment.OperatorId);
        if (scopeError is not null) return scopeError;
        if (assignment.Status != "ACCEPTED") return Results.Conflict(new { error = "Assignment must be accepted" });
        await using var command = db.CreateCommand("""
            SELECT seat_code,passenger_name,status FROM tickets
            WHERE trip_id=@trip AND status IN ('ISSUED','CHECKED_IN') ORDER BY seat_code
            """);
        command.Parameters.AddWithValue("trip", id);
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        return Results.Ok(await ApiHost.ReadRows(command));
    }

    private static async Task<IResult> ChangeBoarding(long id, bool close, bool employeeRoute, HttpRequest request, IHttpClientFactory clients,
        NpgsqlDataSource db, TripQuery.TripQueryClient trips)
    {
        var error = await StaffAccess.RequireAsync(request, clients, employeeRoute ? "EMPLOYEE" : "ADMIN"); if (error is not null) return error;
        if (id < 1) return Results.BadRequest();
        AssignmentTripSnapshot trip;
        try
        {
            trip = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = id },
                new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } },
                deadline: DateTime.UtcNow.AddSeconds(3));
            if (trip.Status != "SCHEDULED" && trip.Status != "BOARDING")
                return Results.Conflict(new { error = "Trip is no longer boarding" });
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound) { return Results.NotFound(); }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.DeadlineExceeded or StatusCode.Unavailable) { return Results.StatusCode(503); }
        if (employeeRoute)
        {
            var (operatorId, shiftId, scopeError) = await EmployeeOperatorScope.GetAsync(request, clients);
            if (scopeError is not null) return scopeError;
            if (operatorId != trip.OperatorId) return Results.NotFound();
            if (shiftId is null) return Results.Conflict(new { error = "Employee must be clocked into an active shift" });
            if (!DateTime.TryParse(trip.DepartureAtUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var departure) ||
                DateTime.UtcNow < departure.AddHours(-2) || DateTime.UtcNow > departure.AddMinutes(15))
                return Results.Conflict(new { error = "Outside boarding window" });
        }
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@trip)", connection, transaction);
        gate.Parameters.AddWithValue("trip", id); await gate.ExecuteNonQueryAsync();
        await using var read = new NpgsqlCommand("SELECT status FROM boarding_sessions WHERE trip_id=@trip FOR UPDATE", connection, transaction);
        read.Parameters.AddWithValue("trip", id);
        var status = (string?)await read.ExecuteScalarAsync();
        if (!close && status == "OPEN" || close && status == "CLOSED")
            return Results.Ok(new { trip_id = id, status });
        if (status == "CLOSED" || close && status != "OPEN")
            return Results.Conflict(new { error = close ? "Boarding must open first" : "Boarding already closed" });
        if (close)
        {
            await using var update = new NpgsqlCommand("UPDATE boarding_sessions SET status='CLOSED',closed_at=now() WHERE trip_id=@trip", connection, transaction);
            update.Parameters.AddWithValue("trip", id); await update.ExecuteNonQueryAsync();
        }
        else
        {
            await using var insert = new NpgsqlCommand("INSERT INTO boarding_sessions(trip_id,status,opened_at) VALUES (@trip,'OPEN',now())", connection, transaction);
            insert.Parameters.AddWithValue("trip", id); await insert.ExecuteNonQueryAsync();
        }
        await OutboxInfrastructure.EnqueueAsync(connection, transaction, "ticket", close ? "boarding.closed" : "boarding.opened", id,
            new { trip_id = id, status = close ? "CLOSED" : "OPEN", actor_id = StaffAccess.AccountId(request) });
        await transaction.CommitAsync();
        return Results.Ok(new { trip_id = id, status = close ? "CLOSED" : "OPEN" });
    }
}
