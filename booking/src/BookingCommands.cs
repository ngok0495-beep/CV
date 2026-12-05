using System.Globalization;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bus.Api;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Npgsql;
using NpgsqlTypes;

public static class BookingCommands
{
    private static readonly SemaphoreSlim Admission = new(16);
    public sealed record SeatPassenger(
        [property: JsonPropertyName("seat_code")] string SeatCode,
        [property: JsonPropertyName("passenger_name")] string PassengerName,
        [property: JsonPropertyName("passenger_phone")] string PassengerPhone);
    public sealed record CreateBookingInput(
        [property: JsonPropertyName("trip_id")] long TripId,
        [property: JsonPropertyName("seats")] SeatPassenger[] Seats);

    public static void Map(WebApplication app)
    {
        app.MapPost("/bookings", Create);
        app.MapGet("/bookings/{id:long}", Get);
        app.MapPost("/bookings/{id:long}/checkout", Checkout);
    }

    private static async Task<IResult> Create(HttpRequest request, CreateBookingInput input, NpgsqlDataSource db,
        SeatReservation.SeatReservationClient trip, IHttpClientFactory clients)
    {
        await Admission.WaitAsync(request.HttpContext.RequestAborted);
        try { return await CreateCore(request, input, db, trip, clients); }
        finally { Admission.Release(); }
    }

    private static async Task<IResult> CreateCore(HttpRequest request, CreateBookingInput input, NpgsqlDataSource db,
        SeatReservation.SeatReservationClient trip, IHttpClientFactory clients)
    {
        if (!TryActor(request, out var actor))
            return request.HttpContext.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Challenge();
        if (!await ServiceSessionValidation.IsActiveAsync(request, clients)) return Results.Challenge();
        var key = request.Headers["Idempotency-Key"].ToString();
        if (key.Length is < 16 or > 128 || key.Any(char.IsWhiteSpace))
            return Results.BadRequest(new { error = "Idempotency-Key must be 16-128 non-space characters" });
        if (input.TripId < 1 || input.Seats is null || input.Seats.Length is < 1 or > 4
            || input.Seats.Any(item => string.IsNullOrWhiteSpace(item.SeatCode) || item.SeatCode.Length > 20
                || string.IsNullOrWhiteSpace(item.PassengerName) || item.PassengerName.Length > 200
                || string.IsNullOrWhiteSpace(item.PassengerPhone) || item.PassengerPhone.Length > 30)
            || input.Seats.Select(item => item.SeatCode).Distinct(StringComparer.Ordinal).Count() != input.Seats.Length)
            return Results.BadRequest(new { error = "Invalid booking request" });
        var ordered = input.Seats.OrderBy(item => item.SeatCode, StringComparer.Ordinal).ToArray();
        var payload = JsonSerializer.Serialize(new CreateBookingInput(input.TripId, ordered));
        var requestHash = Hash(payload);
        var keyHash = Hash(key);
        var operationId = Guid.NewGuid();
        long bookingId;
        long? replayBookingId = null;
        var replayHashConflict = false;
        await using (var connection = await db.OpenConnectionAsync())
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO bookings(user_id,trip_id,total_amount,status,hold_operation_id)
                VALUES (@actor,@trip,0,'PENDING_HOLD',@operation) RETURNING id
                """, connection, transaction))
            {
                insert.Parameters.AddWithValue("actor", actor);
                insert.Parameters.AddWithValue("trip", input.TripId);
                insert.Parameters.AddWithValue("operation", operationId);
                bookingId = (long)(await insert.ExecuteScalarAsync())!;
            }
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO idempotency_keys(actor_id,operation,key_hash,request_hash,booking_id)
                VALUES (@actor,'create_booking',@key,@request,@booking)
                ON CONFLICT DO NOTHING RETURNING booking_id
                """, connection, transaction))
            {
                insert.Parameters.AddWithValue("actor", actor);
                insert.Parameters.AddWithValue("key", keyHash);
                insert.Parameters.AddWithValue("request", requestHash);
                insert.Parameters.AddWithValue("booking", bookingId);
                if (await insert.ExecuteScalarAsync() is null)
                {
                    await transaction.RollbackAsync();
                    await using var prior = new NpgsqlCommand("""
                        SELECT request_hash,booking_id FROM idempotency_keys
                        WHERE actor_id=@actor AND operation='create_booking' AND key_hash=@key
                        """, connection);
                    prior.Parameters.AddWithValue("actor", actor);
                    prior.Parameters.AddWithValue("key", keyHash);
                    await using var reader = await prior.ExecuteReaderAsync();
                    if (!await reader.ReadAsync()) return Results.StatusCode(503);
                    replayHashConflict = reader.GetString(0).Trim() != requestHash;
                    replayBookingId = reader.GetInt64(1);
                }
            }
            if (replayBookingId is null)
            {
                await using var saga = new NpgsqlCommand("""
                    INSERT INTO booking_saga_states(booking_id,operation_id,request_payload,state)
                    VALUES (@booking,@operation,@payload,'PENDING_HOLD')
                    """, connection, transaction);
                saga.Parameters.AddWithValue("booking", bookingId);
                saga.Parameters.AddWithValue("operation", operationId);
                saga.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = payload });
                await saga.ExecuteNonQueryAsync();
                await transaction.CommitAsync();
            }
        }
        if (replayHashConflict) return Results.Conflict(new { error = "Idempotency key belongs to another payload" });
        if (replayBookingId is { } replayId) return await Response(db, replayId, created: false);
        await ProgressAsync(db, trip, bookingId, request.HttpContext.RequestAborted);
        return await Response(db, bookingId, created: true);
    }

    private static async Task<IResult> Get(HttpRequest request, long id, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        if (!TryActor(request, out var actor))
            return request.HttpContext.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Challenge();
        if (!await ServiceSessionValidation.IsActiveAsync(request, clients)) return Results.Challenge();
        await using var owner = db.CreateCommand("SELECT user_id FROM bookings WHERE id=@id");
        owner.Parameters.AddWithValue("id", id);
        var value = await owner.ExecuteScalarAsync();
        if (value is null) return Results.NotFound();
        if ((long)value != actor) return Results.Forbid();
        return await Response(db, id, created: false);
    }

    private static async Task<IResult> Checkout(HttpRequest request, long id, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        if (!TryActor(request, out var actor))
            return request.HttpContext.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Challenge();
        if (!await ServiceSessionValidation.IsActiveAsync(request, clients)) return Results.Challenge();
        await using var command = db.CreateCommand("SELECT user_id,total_amount,status,hold_expires_at FROM bookings WHERE id=@id");
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return Results.NotFound();
        if (reader.GetInt64(0) != actor) return Results.Forbid();
        var amount = reader.GetDecimal(1);
        var status = reader.GetString(2);
        var expires = reader.IsDBNull(3) ? DateTime.MinValue : reader.GetDateTime(3);
        await reader.DisposeAsync();
        if (status != "AWAITING_PAYMENT" || expires <= DateTime.UtcNow)
            return Results.Conflict(new { error = "Booking is not ready for checkout" });
        using var client = clients.CreateClient("payment");
        using var call = new HttpRequestMessage(HttpMethod.Post, "/internal/checkouts")
        {
            Content = JsonContent.Create(new { booking_id = id, actor_id = actor, amount_vnd = amount, hold_expires_at = expires })
        };
        call.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
        try
        {
            using var response = await client.SendAsync(call, request.HttpContext.RequestAborted);
            var body = await response.Content.ReadAsStringAsync(request.HttpContext.RequestAborted);
            return Results.Content(body, "application/json", statusCode: (int)response.StatusCode);
        }
        catch (HttpRequestException) { return Results.StatusCode(503); }
        catch (TaskCanceledException) when (!request.HttpContext.RequestAborted.IsCancellationRequested) { return Results.StatusCode(503); }
    }

    private static bool TryActor(HttpRequest request, out long actor)
    {
        actor = 0;
        return request.HttpContext.User.Identity?.IsAuthenticated == true
            && request.HttpContext.User.IsInRole("USER")
            && long.TryParse(request.HttpContext.User.FindFirstValue("sub"), out actor) && actor > 0;
    }

    public static async Task ProgressAsync(NpgsqlDataSource db, SeatReservation.SeatReservationClient trip,
        long bookingId, CancellationToken token)
    {
        long tripId;
        Guid operationId;
        CreateBookingInput payload;
        await using (var select = db.CreateCommand("""
            SELECT b.trip_id,s.operation_id,s.request_payload::text
            FROM bookings b JOIN booking_saga_states s ON s.booking_id=b.id
            WHERE b.id=@id AND b.status='PENDING_HOLD' AND s.state='PENDING_HOLD'
            """))
        {
            select.Parameters.AddWithValue("id", bookingId);
            await using var reader = await select.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) return;
            tripId = reader.GetInt64(0);
            operationId = reader.GetGuid(1);
            payload = JsonSerializer.Deserialize<CreateBookingInput>(reader.GetString(2))!;
        }
        HoldReply reply;
        try
        {
            var call = new HoldSeatsRequest
            {
                OperationId = operationId.ToString(), BookingId = bookingId.ToString(CultureInfo.InvariantCulture),
                TripId = tripId.ToString(CultureInfo.InvariantCulture)
            };
            call.SeatCodes.AddRange(payload.Seats.Select(item => item.SeatCode));
            reply = await trip.HoldSeatsAsync(call, Metadata(), deadline: DateTime.UtcNow.AddSeconds(4), cancellationToken: token);
        }
        catch (RpcException error) when (error.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
        {
            await using var retry = db.CreateCommand("""
                UPDATE booking_saga_states SET attempts=attempts+1,
                    next_retry_at=now()+interval '5 seconds',last_error=@error,updated_at=now()
                WHERE booking_id=@id AND state='PENDING_HOLD'
                """);
            retry.Parameters.AddWithValue("id", bookingId);
            retry.Parameters.AddWithValue("error", error.StatusCode.ToString());
            await retry.ExecuteNonQueryAsync(token);
            return;
        }
        catch (RpcException error) when (error.StatusCode is StatusCode.FailedPrecondition or StatusCode.NotFound or StatusCode.InvalidArgument or StatusCode.AlreadyExists)
        {
            await FinishFailed(db, bookingId, "CANCELLED", error.Status.Detail, token);
            return;
        }
        if (reply.Status != "ACTIVE")
        {
            await FinishFailed(db, bookingId, "EXPIRED", "Hold expired before booking confirmation", token);
            return;
        }
        var expected = payload.Seats.ToDictionary(item => item.SeatCode, StringComparer.Ordinal);
        if (reply.Seats.Count != expected.Count || reply.Seats.Any(item => !expected.ContainsKey(item.SeatCode))
            || reply.TotalVnd != reply.Seats.Sum(item => item.PriceVnd))
            throw new InvalidOperationException("Trip returned inconsistent hold pricing");
        await using var connection = await db.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var update = new NpgsqlCommand("""
            UPDATE bookings SET status='AWAITING_PAYMENT',hold_id=@hold,
                hold_expires_at=@expires,total_amount=@total,version=version+1,last_error=NULL
            WHERE id=@id AND status='PENDING_HOLD' RETURNING *
            """, connection, transaction);
        update.Parameters.AddWithValue("id", bookingId);
        update.Parameters.AddWithValue("hold", Guid.Parse(reply.HoldId));
        update.Parameters.AddWithValue("expires", DateTime.Parse(reply.ExpiresAtUtc, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal));
        update.Parameters.AddWithValue("total", (decimal)reply.TotalVnd);
        var rows = await ApiHost.ReadRows(update);
        if (rows.Count == 0) return;
        foreach (var seat in reply.Seats)
        {
            var person = expected[seat.SeatCode];
            await using var insert = new NpgsqlCommand("""
                INSERT INTO booking_items(booking_id,seat_code,price,passenger_name,passenger_phone)
                VALUES (@booking,@code,@price,@name,@phone)
                """, connection, transaction);
            insert.Parameters.AddWithValue("booking", bookingId);
            insert.Parameters.AddWithValue("code", seat.SeatCode);
            insert.Parameters.AddWithValue("price", (decimal)seat.PriceVnd);
            insert.Parameters.AddWithValue("name", person.PassengerName.Trim());
            insert.Parameters.AddWithValue("phone", person.PassengerPhone.Trim());
            await insert.ExecuteNonQueryAsync(token);
        }
        await using (var saga = new NpgsqlCommand("UPDATE booking_saga_states SET state='AWAITING_PAYMENT',updated_at=now(),last_error=NULL WHERE booking_id=@id", connection, transaction))
        {
            saga.Parameters.AddWithValue("id", bookingId);
            await saga.ExecuteNonQueryAsync(token);
        }
        await OutboxInfrastructure.EnqueueAsync(connection, transaction, "booking", "bookings.upserted", bookingId, rows[0]);
        await transaction.CommitAsync(token);
    }

    public static async Task ReconcileExpiryAsync(NpgsqlDataSource db, SeatReservation.SeatReservationClient trip,
        long bookingId, Guid operationId, CancellationToken token)
    {
        try
        {
            var hold = await trip.GetHoldStatusAsync(new GetHoldStatusRequest { OperationId = operationId.ToString() },
                Metadata(), deadline: DateTime.UtcNow.AddSeconds(4), cancellationToken: token);
            if (hold.Status is "EXPIRED" or "RELEASED")
                await FinishFailed(db, bookingId, "EXPIRED", "Hold expired or was released", token);
        }
        catch (RpcException error) when (error.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
        { /* Retry on the next worker pass; Trip owns the seat state. */ }
        await using var schedule = db.CreateCommand("""
            UPDATE booking_saga_states SET next_retry_at=now()+interval '15 seconds'
            WHERE booking_id=@id AND state='AWAITING_PAYMENT'
            """);
        schedule.Parameters.AddWithValue("id", bookingId);
        await schedule.ExecuteNonQueryAsync(token);
    }

    private static async Task FinishFailed(NpgsqlDataSource db, long id, string status, string reason, CancellationToken token)
    {
        await using var connection = await db.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var update = new NpgsqlCommand("""
            UPDATE bookings SET status=@status,last_error=@reason,version=version+1
            WHERE id=@id AND status IN ('PENDING_HOLD','AWAITING_PAYMENT') RETURNING *
            """, connection, transaction);
        update.Parameters.AddWithValue("id", id);
        update.Parameters.AddWithValue("status", status);
        update.Parameters.AddWithValue("reason", reason);
        var rows = await ApiHost.ReadRows(update);
        if (rows.Count == 0) return;
        await using (var saga = new NpgsqlCommand("UPDATE booking_saga_states SET state=@status,last_error=@reason,updated_at=now() WHERE booking_id=@id", connection, transaction))
        {
            saga.Parameters.AddWithValue("id", id);
            saga.Parameters.AddWithValue("status", status);
            saga.Parameters.AddWithValue("reason", reason);
            await saga.ExecuteNonQueryAsync(token);
        }
        await OutboxInfrastructure.EnqueueAsync(connection, transaction, "booking", "bookings.upserted", id, rows[0]);
        await transaction.CommitAsync(token);
    }

    private static async Task<IResult> Response(NpgsqlDataSource db, long id, bool created)
    {
        await using var command = db.CreateCommand("SELECT id,user_id,trip_id,total_amount,status,hold_id,hold_expires_at,created_at,version,payment_id FROM bookings WHERE id=@id");
        command.Parameters.AddWithValue("id", id);
        var rows = await ApiHost.ReadRows(command);
        if (rows.Count == 0) return Results.NotFound();
        await using var items = db.CreateCommand("SELECT id,seat_code,price,passenger_name,passenger_phone FROM booking_items WHERE booking_id=@id ORDER BY seat_code");
        items.Parameters.AddWithValue("id", id);
        rows[0]["seats"] = await ApiHost.ReadRows(items);
        var status = (string)rows[0]["status"]!;
        if (status == "PENDING_HOLD") return Results.Accepted($"/bookings/{id}", rows[0]);
        if (created && (status is "CANCELLED" or "EXPIRED")) return Results.Conflict(rows[0]);
        return created ? Results.Created($"/bookings/{id}", rows[0]) : Results.Ok(rows[0]);
    }

    private static Metadata Metadata() => new() { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } };
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
