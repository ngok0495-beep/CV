using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Bus.Api;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Npgsql;

public sealed class BookingPaymentInbox : IOutboxBusinessHandler
{
    public async Task ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, OutboxEnvelope message)
    {
        if (message.Source == "trip" && message.Type == "trip.cancelled")
        {
            var tripId = message.AggregateId;
            await using var update = new NpgsqlCommand("""
                UPDATE bookings SET status=CASE WHEN status='CONFIRMED' THEN 'REFUND_PENDING' ELSE 'CANCELLED' END,
                    version=version+1,last_error='Trip cancelled by admin'
                WHERE trip_id=@trip AND status IN ('PENDING_HOLD','AWAITING_PAYMENT','CONFIRMED')
                RETURNING *
                """, connection, transaction);
            update.Parameters.AddWithValue("trip", tripId);
            var bookings = await ApiHost.ReadRows(update);
            foreach (var booking in bookings)
            {
                var id = long.Parse(booking["id"]!.ToString()!, CultureInfo.InvariantCulture);
                await using (var saga = new NpgsqlCommand("UPDATE booking_saga_states SET state=@state,updated_at=now() WHERE booking_id=@booking", connection, transaction))
                {
                    saga.Parameters.AddWithValue("state", booking["status"]!.ToString()!);
                    saga.Parameters.AddWithValue("booking", id);
                    await saga.ExecuteNonQueryAsync();
                }
                await OutboxInfrastructure.EnqueueAsync(connection, transaction, "booking", "bookings.upserted", id, booking);
                if (booking["status"]?.ToString() != "REFUND_PENDING") continue;
                if (!long.TryParse(booking["payment_id"]?.ToString(), out var paymentId))
                    throw new InvalidOperationException("Confirmed cancelled booking has no payment");
                await using var refund = new NpgsqlCommand("""
                    INSERT INTO booking_refund_requests(booking_id,payment_id,operation_id,reason,amount,fee)
                    VALUES (@booking,@payment,@operation,'Admin cancelled trip',@amount,0)
                    ON CONFLICT (booking_id) DO NOTHING
                    """, connection, transaction);
                refund.Parameters.AddWithValue("booking", id);
                refund.Parameters.AddWithValue("payment", paymentId);
                refund.Parameters.AddWithValue("operation", Guid.NewGuid());
                refund.Parameters.AddWithValue("amount", decimal.Parse(booking["total_amount"]!.ToString()!, CultureInfo.InvariantCulture));
                await refund.ExecuteNonQueryAsync();
            }
            return;
        }
        if (message.Source != "payment" || message.Type is not ("payment.succeeded" or "payment.failed" or "payment.refunded")) return;
        var payload = message.Payload;
        var status = payload.GetProperty("status").GetString()!;
        if (status is not ("SUCCEEDED" or "FAILED" or "REFUNDED")) return;
        var bookingId = long.Parse(payload.GetProperty("booking_id").ToString(), CultureInfo.InvariantCulture);
        var amount = decimal.Parse(payload.GetProperty("amount").ToString(), CultureInfo.InvariantCulture);
        var refundedAmount = status == "REFUNDED" && payload.TryGetProperty("refunded_amount", out var refunded)
            ? decimal.Parse(refunded.ToString(), CultureInfo.InvariantCulture) : (decimal?)null;
        var currency = payload.GetProperty("currency").GetString()!;
        await using var insert = new NpgsqlCommand("""
            INSERT INTO booking_payment_events(event_id,booking_id,payment_id,status,amount,currency,correlation_id,refunded_amount)
            VALUES (@event,@booking,@payment,@status,@amount,@currency,@correlation,@refunded) ON CONFLICT DO NOTHING
            """, connection, transaction);
        insert.Parameters.AddWithValue("event", message.Id);
        insert.Parameters.AddWithValue("booking", bookingId);
        insert.Parameters.AddWithValue("payment", message.AggregateId);
        insert.Parameters.AddWithValue("status", status);
        insert.Parameters.AddWithValue("amount", amount);
        insert.Parameters.Add(new Npgsql.NpgsqlParameter("refunded", NpgsqlTypes.NpgsqlDbType.Numeric) { Value = (object?)refundedAmount ?? DBNull.Value });
        insert.Parameters.AddWithValue("currency", currency);
        insert.Parameters.Add(new Npgsql.NpgsqlParameter("correlation", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)message.CorrelationId ?? DBNull.Value });
        await insert.ExecuteNonQueryAsync();
    }
}

public sealed class BookingPaymentReconciler(NpgsqlDataSource db, SeatReservation.SeatReservationClient trip,
    IHttpClientFactory clients, ILogger<BookingPaymentReconciler> logger) : BackgroundService
{
    private sealed record Event(Guid Id, long BookingId, long PaymentId, string Status, decimal Amount, string Currency, Guid? Correlation, decimal? RefundedAmount);
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var batch = new List<Event>();
                await using (var command = db.CreateCommand("""
                    SELECT event_id,booking_id,payment_id,status,amount,currency,correlation_id,refunded_amount
                    FROM booking_payment_events WHERE processed_at IS NULL AND next_retry_at<=now()
                    ORDER BY received_at LIMIT 20
                    """))
                await using (var reader = await command.ExecuteReaderAsync(stoppingToken))
                    while (await reader.ReadAsync(stoppingToken))
                        batch.Add(new Event(reader.GetGuid(0), reader.GetInt64(1), reader.GetInt64(2),
                            reader.GetString(3), reader.GetDecimal(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetGuid(6),
                            reader.IsDBNull(7) ? null : reader.GetDecimal(7)));
                foreach (var item in batch)
                {
                    try { using var correlation = CorrelationContext.Begin(item.Correlation); await Process(item, stoppingToken); }
                    catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning(error, "Payment event {EventId} will be retried", item.Id);
                        await using var retry = db.CreateCommand("""
                            UPDATE booking_payment_events SET attempts=attempts+1,
                            next_retry_at=now()+interval '5 seconds',last_error=@error WHERE event_id=@id
                            """);
                        retry.Parameters.AddWithValue("id", item.Id);
                        retry.Parameters.AddWithValue("error", error.GetType().Name);
                        await retry.ExecuteNonQueryAsync(stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Payment reconciliation batch failed"); }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task Process(Event item, CancellationToken token)
    {
        string status;
        decimal amount;
        Guid? holdId;
        Guid? operationId;
        await using (var select = db.CreateCommand("""
            SELECT b.status,b.total_amount,b.hold_id,s.operation_id
            FROM bookings b LEFT JOIN booking_saga_states s ON s.booking_id=b.id WHERE b.id=@id
            """))
        {
            select.Parameters.AddWithValue("id", item.BookingId);
            await using var reader = await select.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) throw new InvalidOperationException("Payment booking not found");
            status = reader.GetString(0);
            amount = reader.GetDecimal(1);
            holdId = reader.IsDBNull(2) ? null : reader.GetGuid(2);
            operationId = reader.IsDBNull(3) ? null : reader.GetGuid(3);
        }
        if (item.Amount != amount || item.Currency != "VND")
            throw new InvalidOperationException("Payment amount or currency differs from booking");
        if (item.Status == "REFUNDED")
        {
            if (item.RefundedAmount is { } paidBack)
            {
                await using var expected = db.CreateCommand("SELECT amount FROM booking_refund_requests WHERE booking_id=@booking");
                expected.Parameters.AddWithValue("booking", item.BookingId);
                var requested = await expected.ExecuteScalarAsync(token);
                if (requested is decimal expectedAmount && expectedAmount != paidBack)
                    throw new InvalidOperationException("Refund amount differs from cancellation request");
            }
            if (status == "AWAITING_PAYMENT" && holdId is not null && operationId is not null)
            {
                try
                {
                    await trip.ReleaseHoldAsync(new ChangeHoldRequest { OperationId = operationId.Value.ToString(),
                        HoldId = holdId.Value.ToString(), BookingId = item.BookingId.ToString(CultureInfo.InvariantCulture) },
                        Key(), deadline: DateTime.UtcNow.AddSeconds(4), cancellationToken: token);
                }
                catch (RpcException error) when (error.StatusCode is StatusCode.FailedPrecondition or StatusCode.NotFound)
                { /* A concurrent commit or expired hold is reconciled by booking.refunded. */ }
            }
            if (status != "REFUNDED") await UpdateBooking(item, "REFUNDED", token);
            await using (var done = db.CreateCommand("UPDATE booking_refund_requests SET completed_at=now() WHERE booking_id=@booking AND completed_at IS NULL"))
            { done.Parameters.AddWithValue("booking", item.BookingId); await done.ExecuteNonQueryAsync(token); }
            await MarkProcessed(item.Id, token);
            return;
        }
        if (item.Status == "FAILED")
        {
            if (status == "AWAITING_PAYMENT" && holdId is not null && operationId is not null)
            {
                await trip.ReleaseHoldAsync(new ChangeHoldRequest { OperationId = operationId.Value.ToString(),
                    HoldId = holdId.Value.ToString(), BookingId = item.BookingId.ToString(CultureInfo.InvariantCulture) },
                    Key(), deadline: DateTime.UtcNow.AddSeconds(4), cancellationToken: token);
                await UpdateBooking(item, "CANCELLED", token);
            }
            await MarkProcessed(item.Id, token);
            return;
        }
        if (status == "CONFIRMED") { await MarkProcessed(item.Id, token); return; }
        if (status == "AWAITING_PAYMENT" && holdId is not null && operationId is not null)
        {
            try
            {
                await trip.CommitHoldAsync(new ChangeHoldRequest { OperationId = operationId.Value.ToString(),
                    HoldId = holdId.Value.ToString(), BookingId = item.BookingId.ToString(CultureInfo.InvariantCulture) },
                    Key(), deadline: DateTime.UtcNow.AddSeconds(4), cancellationToken: token);
                if (await UpdateBooking(item, "CONFIRMED", token))
                {
                    await MarkProcessed(item.Id, token);
                    return;
                }
            }
            catch (RpcException error) when (error.StatusCode is StatusCode.FailedPrecondition or StatusCode.NotFound)
            {
                logger.LogWarning("Booking {BookingId} paid after hold was lost", item.BookingId);
            }
        }
        if (status is not ("REFUND_PENDING" or "REFUNDED"))
            await UpdateBooking(item, "REFUND_PENDING", token);
        if (status == "REFUNDED") { await MarkProcessed(item.Id, token); return; }
        using var client = clients.CreateClient("payment");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/refunds")
        {
            Content = JsonContent.Create(new { payment_id = item.PaymentId, booking_id = item.BookingId,
                operation_id = item.Id, reason = "Seat hold unavailable after sandbox payment" })
        };
        request.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
        using var response = await client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        await MarkProcessed(item.Id, token);
    }

    private async Task<bool> UpdateBooking(Event item, string next, CancellationToken token)
    {
        await using var connection = await db.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var update = new NpgsqlCommand("""
            UPDATE bookings SET status=@status,payment_id=@payment,version=version+1
            WHERE id=@id AND status<>@status AND (
                (@status='CONFIRMED' AND status='AWAITING_PAYMENT') OR
                (@status='REFUND_PENDING' AND status IN ('AWAITING_PAYMENT','PENDING_HOLD','CANCELLED','EXPIRED','CONFIRMED')) OR
                (@status='REFUNDED' AND status IN ('AWAITING_PAYMENT','REFUND_PENDING','CONFIRMED','CANCELLED','EXPIRED')) OR
                (@status='CANCELLED' AND status='AWAITING_PAYMENT'))
            RETURNING *
            """, connection, transaction);
        update.Parameters.AddWithValue("status", next);
        update.Parameters.AddWithValue("payment", item.PaymentId);
        update.Parameters.AddWithValue("id", item.BookingId);
        var rows = await ApiHost.ReadRows(update);
        if (rows.Count > 0)
        {
            await using var saga = new NpgsqlCommand("UPDATE booking_saga_states SET state=@state,updated_at=now() WHERE booking_id=@id", connection, transaction);
            saga.Parameters.AddWithValue("state", next);
            saga.Parameters.AddWithValue("id", item.BookingId);
            await saga.ExecuteNonQueryAsync(token);
            await OutboxInfrastructure.EnqueueAsync(connection, transaction, "booking", "bookings.upserted", item.BookingId, rows[0]);
            if (next == "CONFIRMED")
            {
                await using var items = new NpgsqlCommand("""
                    SELECT id AS booking_item_id,seat_code,price,passenger_name FROM booking_items
                    WHERE booking_id=@booking ORDER BY id
                    """, connection, transaction);
                items.Parameters.AddWithValue("booking", item.BookingId);
                var confirmedItems = await ApiHost.ReadRows(items);
                if (confirmedItems.Count == 0) throw new InvalidOperationException("Confirmed booking has no items");
                await OutboxInfrastructure.EnqueueAsync(connection, transaction, "booking", "booking.confirmed",
                    item.BookingId, new { booking_id = item.BookingId, user_id = rows[0]["user_id"],
                        trip_id = rows[0]["trip_id"], items = confirmedItems });
            }
            if (next == "REFUNDED")
                await OutboxInfrastructure.EnqueueAsync(connection, transaction, "booking", "booking.refunded",
                    item.BookingId, new { booking_id = item.BookingId, trip_id = rows[0]["trip_id"],
                        user_id = rows[0]["user_id"] });
        }
        await transaction.CommitAsync(token);
        return rows.Count > 0;
    }

    private async Task MarkProcessed(Guid id, CancellationToken token)
    {
        await using var command = db.CreateCommand("UPDATE booking_payment_events SET processed_at=now(),last_error=NULL WHERE event_id=@id");
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(token);
    }
    private static Metadata Key() => new() { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } };
}
