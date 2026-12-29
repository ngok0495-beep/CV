using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Bus.Api;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Npgsql;

public static class BookingCancelReview
{
    public sealed record RejectInput(string Reason);

    public static void Map(WebApplication app)
    {
        app.MapGet("/admin/cancellation-requests", List);
        app.MapPost("/admin/cancellation-requests/{id:long}/approve", Approve);
        app.MapPost("/admin/cancellation-requests/{id:long}/reject", Reject);
    }

    private static async Task<IResult> List(HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (denied is not null) return denied;
        await using var command = db.CreateCommand("""
            SELECT r.id,r.booking_id,r.employee_id,r.operator_id,r.reason,r.status,r.requested_at,
                   r.decided_at,r.decision_reason,b.trip_id,b.total_amount,b.status AS booking_status
            FROM booking_cancel_requests r JOIN bookings b ON b.id=r.booking_id
            ORDER BY (r.status='PENDING_REVIEW') DESC,r.requested_at DESC LIMIT 100
            """);
        return Results.Ok(await ApiHost.ReadRows(command));
    }

    private static async Task<IResult> Approve(long id, HttpRequest request, NpgsqlDataSource db,
        TripQuery.TripQueryClient trips, IHttpClientFactory clients)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (denied is not null) return denied;
        long bookingId; long tripId; long paymentId; decimal total; string requestStatus; string bookingStatus;
        await using (var command = db.CreateCommand("""
            SELECT r.booking_id,r.status,b.trip_id,b.payment_id,b.total_amount,b.status
            FROM booking_cancel_requests r JOIN bookings b ON b.id=r.booking_id WHERE r.id=@id
            """))
        {
            command.Parameters.AddWithValue("id", id);
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return Results.NotFound();
            bookingId = reader.GetInt64(0); requestStatus = reader.GetString(1); tripId = reader.GetInt64(2);
            paymentId = reader.IsDBNull(3) ? 0 : reader.GetInt64(3);
            total = reader.GetDecimal(4); bookingStatus = reader.GetString(5);
        }
        if (requestStatus == "APPROVED") return Results.Ok(new { request_id = id, status = "APPROVED" });
        if (requestStatus != "PENDING_REVIEW" || bookingStatus != "CONFIRMED" || paymentId < 1)
            return Results.Conflict(new { error = "Cancellation request is no longer eligible" });
        try
        {
            var trip = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = tripId },
                new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } },
                deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: request.HttpContext.RequestAborted);
            if (trip.Status != "SCHEDULED") return Results.Conflict(new { error = "Trip is not scheduled" });
            var departure = DateTimeOffset.Parse(trip.DepartureAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            var policy = BookingCancellation.Policy(total, departure, DateTimeOffset.UtcNow);
            if (policy is null) return Results.Conflict(new { error = "Cancellation closes 2 hours before departure" });
            using var call = new HttpRequestMessage(HttpMethod.Get, $"/internal/bookings/{bookingId}/checkin-status");
            call.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
            using var response = await clients.CreateClient("ticket-status").SendAsync(call, request.HttpContext.RequestAborted);
            if (!response.IsSuccessStatusCode) return Results.StatusCode(503);
            using var payload = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(request.HttpContext.RequestAborted));
            if (payload.RootElement.GetProperty("any_checked_in").GetBoolean())
                return Results.Conflict(new { error = "Checked-in ticket cannot be cancelled" });
            await using var connection = await db.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using var update = new NpgsqlCommand("""
                UPDATE bookings SET status='REFUND_PENDING',version=version+1
                WHERE id=@booking AND status='CONFIRMED' AND payment_id=@payment RETURNING *
                """, connection, transaction);
            update.Parameters.AddWithValue("booking", bookingId); update.Parameters.AddWithValue("payment", paymentId);
            var rows = await ApiHost.ReadRows(update);
            if (rows.Count == 0) return Results.Conflict(new { error = "Booking changed; reload queue" });
            await using var review = new NpgsqlCommand("""
                UPDATE booking_cancel_requests SET status='APPROVED',decided_at=now(),decided_by=@admin
                WHERE id=@id AND status='PENDING_REVIEW' RETURNING id
                """, connection, transaction);
            review.Parameters.AddWithValue("id", id); review.Parameters.AddWithValue("admin", StaffAccess.AccountId(request));
            if (await review.ExecuteScalarAsync() is null) return Results.Conflict(new { error = "Request already reviewed" });
            await using var refund = new NpgsqlCommand("""
                INSERT INTO booking_refund_requests(booking_id,payment_id,operation_id,reason,amount,fee)
                VALUES (@booking,@payment,@operation,'Approved counter booking cancellation',@amount,@fee)
                """, connection, transaction);
            refund.Parameters.AddWithValue("booking", bookingId); refund.Parameters.AddWithValue("payment", paymentId);
            refund.Parameters.AddWithValue("operation", Guid.NewGuid()); refund.Parameters.AddWithValue("amount", policy.Value.Refund);
            refund.Parameters.AddWithValue("fee", policy.Value.Fee);
            await refund.ExecuteNonQueryAsync();
            await OutboxInfrastructure.EnqueueAsync(connection, transaction, "booking", "bookings.upserted", bookingId, rows[0]);
            await transaction.CommitAsync();
            return Results.Accepted($"/admin/cancellation-requests", new { request_id = id, status = "APPROVED",
                fee_vnd = policy.Value.Fee, refund_amount_vnd = policy.Value.Refund });
        }
        catch (Exception error) when (error is RpcException or HttpRequestException or TaskCanceledException or JsonException or FormatException)
        { return Results.StatusCode(503); }
    }

    private static async Task<IResult> Reject(long id, RejectInput input, HttpRequest request,
        NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (denied is not null) return denied;
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 500) return Results.BadRequest();
        await using var command = db.CreateCommand("""
            UPDATE booking_cancel_requests
            SET status='REJECTED',decided_at=now(),decided_by=@admin,decision_reason=@reason
            WHERE id=@id AND status='PENDING_REVIEW' RETURNING id
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("admin", StaffAccess.AccountId(request));
        command.Parameters.AddWithValue("reason", input.Reason.Trim());
        return await command.ExecuteScalarAsync() is not null
            ? Results.Ok(new { request_id = id, status = "REJECTED" })
            : Results.Conflict(new { error = "Request not pending or missing" });
    }
}
