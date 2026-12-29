using System.Globalization;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Bus.Api;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Npgsql;

public static class BookingCancellation
{
    public sealed record CancelInput(decimal ExpectedFeeVnd, decimal ExpectedRefundAmountVnd);
    public static (decimal Fee, decimal Refund)? Policy(decimal total, DateTimeOffset departure, DateTimeOffset now)
    {
        var hours = (departure - now).TotalHours;
        if (total <= 0 || hours < 2) return null;
        var fee = hours >= 24 ? 0 : Math.Min(total - 1, decimal.Ceiling(total * 0.10m));
        return (fee, total - fee);
    }
    public static void Map(WebApplication app)
    {
        app.MapGet("/bookings/{id:long}/cancellation-quote", Quote);
        app.MapPost("/bookings/{id:long}/cancel", Cancel);
    }

    private static async Task<IResult> Quote(long id, HttpRequest request, NpgsqlDataSource db,
        TripQuery.TripQueryClient trips, IHttpClientFactory clients)
    {
        var check = await Check(id, request, db, trips, clients);
        return check.Error ?? Results.Ok(new { booking_id = id, fee_vnd = check.Fee,
            refund_amount_vnd = check.Refund, policy = "Free at least 24h before departure; 10% fee from 2h to 24h; unavailable within 2h." });
    }

    private static async Task<IResult> Cancel(long id, CancelInput input, HttpRequest request, NpgsqlDataSource db,
        TripQuery.TripQueryClient trips, IHttpClientFactory clients)
    {
        var check = await Check(id, request, db, trips, clients);
        if (check.Error is not null) return check.Error;
        if (input.ExpectedFeeVnd != check.Fee || input.ExpectedRefundAmountVnd != check.Refund)
            return Results.Conflict(new { error = "Cancellation quote changed; review the fee again" });
        await using var connection = await db.OpenConnectionAsync(request.HttpContext.RequestAborted);
        await using var transaction = await connection.BeginTransactionAsync(request.HttpContext.RequestAborted);
        await using var update = new NpgsqlCommand("""
            UPDATE bookings SET status='REFUND_PENDING',version=version+1
            WHERE id=@id AND user_id=@actor AND status='CONFIRMED' AND payment_id=@payment
            RETURNING *
            """, connection, transaction);
        update.Parameters.AddWithValue("id", id);
        update.Parameters.AddWithValue("actor", check.Actor);
        update.Parameters.AddWithValue("payment", check.PaymentId);
        var rows = await ApiHost.ReadRows(update);
        if (rows.Count == 0) return Results.Conflict(new { error = "Booking status changed; reload and try again" });
        await using var insert = new NpgsqlCommand("""
            INSERT INTO booking_refund_requests(booking_id,payment_id,operation_id,reason,amount,fee)
            VALUES (@booking,@payment,@operation,'Customer cancellation',@amount,@fee)
            """, connection, transaction);
        insert.Parameters.AddWithValue("booking", id);
        insert.Parameters.AddWithValue("payment", check.PaymentId);
        insert.Parameters.AddWithValue("operation", Guid.NewGuid());
        insert.Parameters.AddWithValue("amount", check.Refund);
        insert.Parameters.AddWithValue("fee", check.Fee);
        await insert.ExecuteNonQueryAsync();
        await OutboxInfrastructure.EnqueueAsync(connection, transaction, "booking", "bookings.upserted", id, rows[0]);
        await transaction.CommitAsync(request.HttpContext.RequestAborted);
        return Results.Accepted($"/bookings/{id}", new { booking_id = id, status = "REFUND_PENDING",
            fee_vnd = check.Fee, refund_amount_vnd = check.Refund });
    }

    private static async Task<(IResult? Error, long Actor, long PaymentId, decimal Fee, decimal Refund)> Check(
        long id, HttpRequest request, NpgsqlDataSource db, TripQuery.TripQueryClient trips, IHttpClientFactory clients)
    {
        if (!request.HttpContext.User.IsInRole("USER") ||
            !long.TryParse(request.HttpContext.User.FindFirstValue("sub"), out var actor))
            return (request.HttpContext.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Challenge(), 0, 0, 0, 0);
        if (!await ServiceSessionValidation.IsActiveAsync(request, clients)) return (Results.Challenge(), 0, 0, 0, 0);
        long tripId; long paymentId; decimal total; string status;
        await using (var booking = db.CreateCommand("SELECT trip_id,payment_id,total_amount,status FROM bookings WHERE id=@id AND user_id=@actor"))
        {
            booking.Parameters.AddWithValue("id", id); booking.Parameters.AddWithValue("actor", actor);
            await using var reader = await booking.ExecuteReaderAsync(request.HttpContext.RequestAborted);
            if (!await reader.ReadAsync()) return (Results.NotFound(), 0, 0, 0, 0);
            tripId = reader.GetInt64(0);
            paymentId = reader.IsDBNull(1) ? 0 : reader.GetInt64(1);
            total = reader.GetDecimal(2); status = reader.GetString(3);
        }
        if (status != "CONFIRMED" || paymentId < 1)
            return (Results.Conflict(new { error = "Only paid confirmed bookings can be cancelled" }), 0, 0, 0, 0);
        try
        {
            var trip = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = tripId },
                new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } },
                deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: request.HttpContext.RequestAborted);
            if (trip.Status != "SCHEDULED") return (Results.Conflict(new { error = "Trip is not scheduled" }), 0, 0, 0, 0);
            var departure = DateTimeOffset.Parse(trip.DepartureAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            var policy = Policy(total, departure, DateTimeOffset.UtcNow);
            if (policy is null) return (Results.Conflict(new { error = "Cancellation closes 2 hours before departure" }), 0, 0, 0, 0);
            using var call = new HttpRequestMessage(HttpMethod.Get, $"/internal/bookings/{id}/checkin-status");
            call.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
            using var response = await clients.CreateClient("ticket-status").SendAsync(call, request.HttpContext.RequestAborted);
            if (!response.IsSuccessStatusCode) return (Results.StatusCode(503), 0, 0, 0, 0);
            using var payload = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(request.HttpContext.RequestAborted));
            if (payload.RootElement.GetProperty("any_checked_in").GetBoolean())
                return (Results.Conflict(new { error = "Checked-in ticket cannot be cancelled" }), 0, 0, 0, 0);
            return (null, actor, paymentId, policy.Value.Fee, policy.Value.Refund);
        }
        catch (Exception error) when (error is RpcException or HttpRequestException or TaskCanceledException or JsonException or FormatException)
        { return (Results.StatusCode(503), 0, 0, 0, 0); }
    }
}

public sealed class BookingRefundWorker(NpgsqlDataSource db, IHttpClientFactory clients, ILogger<BookingRefundWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var command = db.CreateCommand("""
                    SELECT r.booking_id,r.payment_id,r.operation_id,r.reason,r.amount
                    FROM booking_refund_requests r JOIN bookings b ON b.id=r.booking_id
                    WHERE r.completed_at IS NULL AND r.next_retry_at<=now() AND b.status='REFUND_PENDING'
                    ORDER BY r.requested_at LIMIT 20
                    """);
                var rows = await ApiHost.ReadRows(command);
                foreach (var row in rows)
                {
                    var bookingId = long.Parse(row["booking_id"]!.ToString()!, CultureInfo.InvariantCulture);
                    try
                    {
                        using var call = new HttpRequestMessage(HttpMethod.Post, "/internal/refunds")
                        {
                            Content = JsonContent.Create(new { payment_id = row["payment_id"], booking_id = bookingId,
                                operation_id = row["operation_id"], reason = row["reason"], amount_vnd = row["amount"] })
                        };
                        call.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
                        using var response = await clients.CreateClient("payment").SendAsync(call, stoppingToken);
                        response.EnsureSuccessStatusCode();
                        await using var next = db.CreateCommand("UPDATE booking_refund_requests SET next_retry_at=now()+interval '30 seconds' WHERE booking_id=@id");
                        next.Parameters.AddWithValue("id", bookingId);
                        await next.ExecuteNonQueryAsync(stoppingToken);
                    }
                    catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning(error, "Refund request for booking {BookingId} will retry", bookingId);
                        await using var retry = db.CreateCommand("UPDATE booking_refund_requests SET attempts=attempts+1,next_retry_at=now()+interval '10 seconds',last_error=@error WHERE booking_id=@id");
                        retry.Parameters.AddWithValue("id", bookingId);
                        retry.Parameters.AddWithValue("error", error.GetType().Name);
                        await retry.ExecuteNonQueryAsync(stoppingToken);
                    }
                }
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested) { logger.LogWarning(error, "Refund batch failed"); }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }
}
