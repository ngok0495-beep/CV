using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Bus.Api;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Npgsql;

public static class TicketCheckinEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapPost("/tickets/check-in", CheckIn);
        app.MapPost("/internal/employee/checkin-summary", CheckinSummary);
        app.MapGet("/internal/bookings/{id:long}/checkin-status", BookingCheckinStatus);
    }

    private static async Task<IResult> BookingCheckinStatus(long id, HttpRequest request, NpgsqlDataSource db)
    {
        if (!ApiHost.Authorized(request)) return Results.Unauthorized();
        if (id < 1) return Results.BadRequest();
        await using var command = db.CreateCommand("SELECT EXISTS(SELECT 1 FROM tickets WHERE booking_id=@id AND status='CHECKED_IN')");
        command.Parameters.AddWithValue("id", id);
        return Results.Ok(new { any_checked_in = (bool)(await command.ExecuteScalarAsync())! });
    }

    private static async Task<IResult> CheckinSummary(EmployeeShiftWindow window, HttpRequest request, NpgsqlDataSource db)
    {
        if (!ApiHost.Authorized(request)) return Results.Unauthorized();
        if (window.ShiftId < 1 || window.EmployeeId < 1 || window.OperatorId < 1) return Results.BadRequest();
        await using var command = db.CreateCommand("""
            SELECT count(*) FROM checkin_records
            WHERE shift_id=@shift AND employee_id=@employee AND operator_id=@operator
              AND checked_in_at>=@start AND checked_in_at<@end
            """);
        command.Parameters.AddWithValue("shift", window.ShiftId);
        command.Parameters.AddWithValue("employee", window.EmployeeId);
        command.Parameters.AddWithValue("operator", window.OperatorId);
        command.Parameters.AddWithValue("start", window.StartsAt.UtcDateTime);
        command.Parameters.AddWithValue("end", window.EndsAt.UtcDateTime);
        return Results.Ok(new { checkin_count = (long)(await command.ExecuteScalarAsync())! });
    }

    public sealed record CheckinInput(
        [property: JsonPropertyName("trip_id")] long TripId,
        [property: JsonPropertyName("qr_payload")] string QrPayload);

    private static async Task<IResult> CheckIn(CheckinInput input, HttpRequest request, IHttpClientFactory clients,
        NpgsqlDataSource db, TripQuery.TripQueryClient trips)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
        if (!Guid.TryParse(request.Headers["Idempotency-Key"], out var key) || key == Guid.Empty || input.TripId < 1 ||
            string.IsNullOrWhiteSpace(input.QrPayload) || input.QrPayload.Length > 160)
            return Results.BadRequest(new { error = "Trip, QR and Idempotency-Key UUID required" });
        var segments = input.QrPayload.Split(':');
        if (segments.Length != 4 || segments[0] != "busbooking" || segments[1] != "v1" ||
            !long.TryParse(segments[2], out var ticketId) || ticketId < 1 ||
            segments[3].Length != 64 || !segments[3].All(Uri.IsHexDigit))
            return Results.BadRequest(new { error = "Invalid QR payload" });
        var (operatorId, shiftId, scopeError) = await EmployeeOperatorScope.GetAsync(request, clients);
        if (scopeError is not null) return scopeError;
        if (shiftId is null) return Results.Conflict(new { error = "Employee must be clocked into an active shift" });
        try
        {
            var trip = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = input.TripId },
                new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } },
                deadline: DateTime.UtcNow.AddSeconds(3));
            if (trip.OperatorId != operatorId) return Results.NotFound();
            if (trip.Status != "BOARDING") return Results.Conflict(new { error = "Trip is not boarding" });
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound) { return Results.NotFound(); }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded) { return Results.StatusCode(503); }

        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var session = new NpgsqlCommand("SELECT status FROM boarding_sessions WHERE trip_id=@trip FOR SHARE", connection, transaction);
        session.Parameters.AddWithValue("trip", input.TripId);
        if ((string?)await session.ExecuteScalarAsync() != "OPEN") return Results.Conflict(new { error = "Boarding is closed" });
        await using var ticket = new NpgsqlCommand("SELECT trip_id,status,qr_token_hash,booking_verified_at FROM tickets WHERE id=@id FOR UPDATE", connection, transaction);
        ticket.Parameters.AddWithValue("id", ticketId);
        long ticketTrip; string ticketStatus, storedHash; bool verified;
        await using (var reader = await ticket.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) return Results.NotFound();
            ticketTrip = reader.GetInt64(0); ticketStatus = reader.GetString(1);
            storedHash = reader.IsDBNull(2) ? "" : reader.GetString(2).Trim(); verified = !reader.IsDBNull(3);
        }
        if (ticketTrip != input.TripId) return Results.Conflict(new { error = "Ticket belongs to another trip" });
        var suppliedHash = TicketBookingInbox.Hash(segments[3].ToLowerInvariant());
        if (storedHash.Length != 64 || !CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(storedHash), Convert.FromHexString(suppliedHash)))
            return Results.Conflict(new { error = "Invalid ticket token" });
        if (!verified || ticketStatus == "VOIDED") return Results.Conflict(new { error = "Ticket is not valid for check-in" });
        if (ticketStatus == "CHECKED_IN")
        {
            await using var prior = new NpgsqlCommand("SELECT employee_id,idempotency_key FROM checkin_records WHERE ticket_id=@id", connection, transaction);
            prior.Parameters.AddWithValue("id", ticketId);
            await using var reader = await prior.ExecuteReaderAsync();
            if (await reader.ReadAsync() && reader.GetInt64(0) == StaffAccess.AccountId(request) && reader.GetGuid(1) == key)
                return Results.Ok(new { ticket_id = ticketId, status = "CHECKED_IN" });
            return Results.Conflict(new { error = "Ticket already checked in" });
        }
        await using var duplicate = new NpgsqlCommand("SELECT ticket_id FROM checkin_records WHERE idempotency_key=@key", connection, transaction);
        duplicate.Parameters.AddWithValue("key", key);
        if (await duplicate.ExecuteScalarAsync() is not null) return Results.Conflict(new { error = "Idempotency key reused" });
        await using var update = new NpgsqlCommand("UPDATE tickets SET status='CHECKED_IN' WHERE id=@id AND status='ISSUED'", connection, transaction);
        update.Parameters.AddWithValue("id", ticketId);
        if (await update.ExecuteNonQueryAsync() != 1) return Results.Conflict(new { error = "Ticket cannot be checked in" });
        await using var insert = new NpgsqlCommand("""
            INSERT INTO checkin_records(ticket_id,trip_id,employee_id,operator_id,shift_id,idempotency_key)
            VALUES (@ticket,@trip,@employee,@operator,@shift,@key)
            """, connection, transaction);
        insert.Parameters.AddWithValue("ticket", ticketId); insert.Parameters.AddWithValue("trip", input.TripId);
        insert.Parameters.AddWithValue("employee", StaffAccess.AccountId(request)); insert.Parameters.AddWithValue("operator", operatorId!.Value);
        insert.Parameters.AddWithValue("shift", shiftId.Value); insert.Parameters.AddWithValue("key", key);
        try { await insert.ExecuteNonQueryAsync(); }
        catch (PostgresException ex) when (ex.SqlState == "23505") { return Results.Conflict(new { error = "Idempotency key reused" }); }
        await OutboxInfrastructure.EnqueueAsync(connection, transaction, "ticket", "ticket.checked_in", ticketId,
            new { ticket_id = ticketId, trip_id = input.TripId, employee_id = StaffAccess.AccountId(request), operator_id = operatorId, shift_id = shiftId });
        await transaction.CommitAsync();
        return Results.Ok(new { ticket_id = ticketId, status = "CHECKED_IN" });
    }
}
