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
    public sealed record EmployeeCreateInput(
        [property: JsonPropertyName("customer_user_id")] long CustomerUserId,
        [property: JsonPropertyName("trip_id")] long TripId,
        [property: JsonPropertyName("seats")] SeatPassenger[] Seats);
    public sealed record CancelRequestInput(string Reason);

    public static void Map(WebApplication app)
    {
        app.MapPost("/bookings", Create);
        app.MapGet("/bookings/me", GetMine);
        app.MapGet("/bookings/{id:long}", Get);
        app.MapPost("/bookings/{id:long}/checkout", Checkout);
        app.MapPost("/employee/bookings", EmployeeCreate);
        app.MapGet("/employee/bookings", EmployeeList);
        app.MapGet("/employee/bookings/{id:long}", EmployeeGet);
        app.MapPost("/employee/bookings/{id:long}/checkout", EmployeeCheckout);
        app.MapPost("/employee/bookings/{id:long}/cancel-request", EmployeeCancelRequest);
        app.MapPost("/internal/employee/sales-summary", SalesSummary);
    }

    private static async Task<IResult> Create(HttpRequest request, CreateBookingInput input, NpgsqlDataSource db,
        SeatReservation.SeatReservationClient trip, IHttpClientFactory clients)
    {
        if (!TryActor(request, out var actor))
            return request.HttpContext.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Challenge();
        if (!await ServiceSessionValidation.IsActiveAsync(request, clients)) return Results.Challenge();
        await Admission.WaitAsync(request.HttpContext.RequestAborted);
        try { return await CreateCore(request, input, db, trip, clients, actor, actor, "create_booking", null, null); }
        finally { Admission.Release(); }
    }

    private static async Task<IResult> CreateCore(HttpRequest request, CreateBookingInput input, NpgsqlDataSource db,
        SeatReservation.SeatReservationClient trip, IHttpClientFactory clients, long actor, long keyActor, string operation, long? createdBy, long? operatorId)
    {
        if (Environment.GetEnvironmentVariable("REQUIRE_VERIFIED_EMAIL_FOR_BOOKING") == "true")
        {
            try
            {
                using var eligibility = new HttpRequestMessage(HttpMethod.Get, $"/internal/auth/accounts/{actor}/booking-eligibility");
                eligibility.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
                using var response = await clients.CreateClient("auth-session").SendAsync(eligibility, request.HttpContext.RequestAborted);
                if (!response.IsSuccessStatusCode) return Results.StatusCode(503);
                using var eligibilityPayload = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(request.HttpContext.RequestAborted));
                if (!eligibilityPayload.RootElement.GetProperty("eligible").GetBoolean())
                    return Results.Json(new { error = "Verify your account email before booking" }, statusCode: 403);
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
            { return Results.StatusCode(503); }
        }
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
        var requestHash = Hash(createdBy is null ? payload : $"{actor}|{operatorId}|{payload}");
        var keyHash = Hash(key);
        var operationId = Guid.NewGuid();
        long bookingId;
        long? replayBookingId = null;
        var replayHashConflict = false;
        await using (var connection = await db.OpenConnectionAsync())
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            // Serialize creates for one customer across Booking replicas before counting active holds.
            await using (var actorLock = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@actor)", connection, transaction))
            {
                actorLock.Parameters.AddWithValue("actor", actor);
                await actorLock.ExecuteNonQueryAsync();
            }
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO bookings(user_id,trip_id,total_amount,status,hold_operation_id,created_by_employee_id,operator_id)
                VALUES (@actor,@trip,0,'PENDING_HOLD',@operation,@employee,@operator) RETURNING id
                """, connection, transaction))
            {
                insert.Parameters.AddWithValue("actor", actor);
                insert.Parameters.AddWithValue("trip", input.TripId);
                insert.Parameters.AddWithValue("operation", operationId);
                insert.Parameters.AddWithValue("employee", (object?)createdBy ?? DBNull.Value);
                insert.Parameters.AddWithValue("operator", (object?)operatorId ?? DBNull.Value);
                bookingId = (long)(await insert.ExecuteScalarAsync())!;
            }
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO idempotency_keys(actor_id,operation,key_hash,request_hash,booking_id)
                VALUES (@actor,@operation,@key,@request,@booking)
                ON CONFLICT DO NOTHING RETURNING booking_id
                """, connection, transaction))
            {
                insert.Parameters.AddWithValue("actor", keyActor);
                insert.Parameters.AddWithValue("operation", operation);
                insert.Parameters.AddWithValue("key", keyHash);
                insert.Parameters.AddWithValue("request", requestHash);
                insert.Parameters.AddWithValue("booking", bookingId);
                if (await insert.ExecuteScalarAsync() is null)
                {
                    await transaction.RollbackAsync();
                    await using var prior = new NpgsqlCommand("""
                        SELECT request_hash,booking_id FROM idempotency_keys
                        WHERE actor_id=@actor AND operation=@operation AND key_hash=@key
                        """, connection);
                    prior.Parameters.AddWithValue("actor", keyActor);
                    prior.Parameters.AddWithValue("operation", operation);
                    prior.Parameters.AddWithValue("key", keyHash);
                    await using var reader = await prior.ExecuteReaderAsync();
                    if (!await reader.ReadAsync()) return Results.StatusCode(503);
                    replayHashConflict = reader.GetString(0).Trim() != requestHash;
                    replayBookingId = reader.GetInt64(1);
                }
            }
            if (replayBookingId is null)
            {
                await using var activeHolds = new NpgsqlCommand("""
                    SELECT count(*) FROM bookings
                    WHERE user_id=@actor AND (
                        status='PENDING_HOLD' OR
                        (status='AWAITING_PAYMENT' AND hold_expires_at > now()))
                    """, connection, transaction);
                activeHolds.Parameters.AddWithValue("actor", actor);
                if ((long)(await activeHolds.ExecuteScalarAsync())! > 3)
                    return Results.Conflict(new { error = "A customer may hold at most 3 active bookings" });
                await using var saga = new NpgsqlCommand("""
                    INSERT INTO booking_saga_states(booking_id,operation_id,request_payload,state,correlation_id)
                    VALUES (@booking,@operation,@payload,'PENDING_HOLD',@correlation)
                    """, connection, transaction);
                saga.Parameters.AddWithValue("booking", bookingId);
                saga.Parameters.AddWithValue("operation", operationId);
                saga.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = payload });
                saga.Parameters.Add(new NpgsqlParameter("correlation", NpgsqlDbType.Uuid) { Value = (object?)CorrelationContext.Current ?? DBNull.Value });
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

    private static async Task<IResult> GetMine(HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        if (!TryActor(request, out var actor))
            return request.HttpContext.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Challenge();
        if (!await ServiceSessionValidation.IsActiveAsync(request, clients)) return Results.Challenge();
        await using var command = db.CreateCommand("""
            SELECT id,trip_id,total_amount,status,hold_expires_at,created_at,payment_id
            FROM bookings WHERE user_id=@actor ORDER BY created_at DESC,id DESC LIMIT 100
            """);
        command.Parameters.AddWithValue("actor", actor);
        return Results.Ok(await ApiHost.ReadRows(command));
    }

    private static async Task<IResult> Checkout(HttpRequest request, long id, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        if (!TryActor(request, out var actor))
            return request.HttpContext.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Challenge();
        if (!await ServiceSessionValidation.IsActiveAsync(request, clients)) return Results.Challenge();
        return await CheckoutCore(request, id, actor, db, clients);
    }

    private static async Task<IResult> EmployeeCreate(HttpRequest request, EmployeeCreateInput input, NpgsqlDataSource db,
        SeatReservation.SeatReservationClient seats, TripQuery.TripQueryClient trips, IHttpClientFactory clients)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
        if (input.CustomerUserId < 1 || input.TripId < 1) return Results.BadRequest();
        var (operatorId, shiftId, scopeError) = await EmployeeOperatorScope.GetAsync(request, clients);
        if (scopeError is not null) return scopeError;
        if (shiftId is null) return Results.Conflict(new { error = "Employee must be clocked into an active shift" });
        try
        {
            var snapshot = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = input.TripId }, Metadata(),
                deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: request.HttpContext.RequestAborted);
            if (snapshot.OperatorId != operatorId) return Results.NotFound();
            if (snapshot.Status != "SCHEDULED") return Results.Conflict(new { error = "Trip is not open for sale" });
        }
        catch (RpcException rpc) when (rpc.StatusCode == StatusCode.NotFound) { return Results.NotFound(); }
        catch (RpcException rpc) when (rpc.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded) { return Results.StatusCode(503); }
        using var lookup = new HttpRequestMessage(HttpMethod.Get, $"/users/{input.CustomerUserId}");
        lookup.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
        try
        {
            using var response = await clients.CreateClient("user-lookup").SendAsync(lookup, request.HttpContext.RequestAborted);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return Results.Conflict(new { error = "Customer account not found" });
            if (!response.IsSuccessStatusCode) return Results.StatusCode(503);
            using var profile = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(request.HttpContext.RequestAborted));
            if (profile.RootElement.GetProperty("role").GetString() != "USER") return Results.Conflict(new { error = "Customer must be a User" });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return Results.StatusCode(503); }
        await Admission.WaitAsync(request.HttpContext.RequestAborted);
        try { return await CreateCore(request, new CreateBookingInput(input.TripId, input.Seats), db, seats, clients,
            input.CustomerUserId, StaffAccess.AccountId(request), "employee_create_booking", StaffAccess.AccountId(request), operatorId); }
        finally { Admission.Release(); }
    }

    private static async Task<IResult> EmployeeList(HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
        var (operatorId, _, scopeError) = await EmployeeOperatorScope.GetAsync(request, clients);
        if (scopeError is not null) return scopeError;
        await using var command = db.CreateCommand("""
            SELECT id,user_id,trip_id,total_amount,status,created_by_employee_id,created_at,payment_id
            FROM bookings WHERE operator_id=@operator AND created_by_employee_id IS NOT NULL
            ORDER BY created_at DESC LIMIT 100
            """);
        command.Parameters.AddWithValue("operator", operatorId!.Value);
        return Results.Ok(await ApiHost.ReadRows(command));
    }

    private static async Task<IResult> SalesSummary(EmployeeShiftWindow window, HttpRequest request, NpgsqlDataSource db)
    {
        if (!ApiHost.Authorized(request)) return Results.Unauthorized();
        if (window.ShiftId < 1 || window.EmployeeId < 1 || window.OperatorId < 1 ||
            window.StartsAt.Offset != TimeSpan.Zero || window.EndsAt.Offset != TimeSpan.Zero || window.EndsAt <= window.StartsAt)
            return Results.BadRequest();
        await using var command = db.CreateCommand("""
            SELECT count(*),count(*) FILTER (WHERE status='CONFIRMED'),
                coalesce(sum(total_amount) FILTER (WHERE status='CONFIRMED'),0)
            FROM bookings WHERE created_by_employee_id=@employee AND operator_id=@operator
              AND created_at>=@start AND created_at<@end
            """);
        command.Parameters.AddWithValue("employee", window.EmployeeId);
        command.Parameters.AddWithValue("operator", window.OperatorId);
        command.Parameters.AddWithValue("start", window.StartsAt.UtcDateTime);
        command.Parameters.AddWithValue("end", window.EndsAt.UtcDateTime);
        await using var reader = await command.ExecuteReaderAsync(); await reader.ReadAsync();
        return Results.Ok(new { sales_count = reader.GetInt64(0), confirmed_count = reader.GetInt64(1),
            confirmed_amount_vnd = reader.GetDecimal(2) });
    }

    private static async Task<IResult> EmployeeGet(long id, HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
        var (operatorId, _, scopeError) = await EmployeeOperatorScope.GetAsync(request, clients);
        if (scopeError is not null) return scopeError;
        bool exists;
        await using (var command = db.CreateCommand("SELECT id FROM bookings WHERE id=@id AND operator_id=@operator AND created_by_employee_id IS NOT NULL"))
        {
            command.Parameters.AddWithValue("id", id); command.Parameters.AddWithValue("operator", operatorId!.Value);
            exists = await command.ExecuteScalarAsync() is not null;
        }
        return exists ? await Response(db, id, created: false) : Results.NotFound();
    }

    private static async Task<IResult> EmployeeCheckout(long id, HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
        var (operatorId, shiftId, scopeError) = await EmployeeOperatorScope.GetAsync(request, clients);
        if (scopeError is not null) return scopeError;
        if (shiftId is null) return Results.Conflict(new { error = "Employee must be clocked into an active shift" });
        long? userId;
        await using (var owner = db.CreateCommand("SELECT user_id FROM bookings WHERE id=@id AND operator_id=@operator AND created_by_employee_id IS NOT NULL"))
        {
            owner.Parameters.AddWithValue("id", id); owner.Parameters.AddWithValue("operator", operatorId!.Value);
            userId = await owner.ExecuteScalarAsync() is long value ? value : null;
        }
        return userId is { } ownerId ? await CheckoutCore(request, id, ownerId, db, clients) : Results.NotFound();
    }

    private static async Task<IResult> EmployeeCancelRequest(long id, CancelRequestInput input, HttpRequest request,
        NpgsqlDataSource db, TripQuery.TripQueryClient trips, IHttpClientFactory clients)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
        if (id < 1 || !Guid.TryParse(request.Headers["Idempotency-Key"], out var key) || key == Guid.Empty ||
            string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 500) return Results.BadRequest();
        var (operatorId, shiftId, scopeError) = await EmployeeOperatorScope.GetAsync(request, clients);
        if (scopeError is not null) return scopeError;
        if (shiftId is null) return Results.Conflict(new { error = "Employee must be clocked into an active shift" });
        long tripId; string status;
        await using (var booking = db.CreateCommand("SELECT trip_id,status FROM bookings WHERE id=@id AND operator_id=@operator AND created_by_employee_id IS NOT NULL"))
        {
            booking.Parameters.AddWithValue("id", id); booking.Parameters.AddWithValue("operator", operatorId!.Value);
            await using var reader = await booking.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return Results.NotFound();
            tripId = reader.GetInt64(0); status = reader.GetString(1);
        }
        if (status != "CONFIRMED") return Results.Conflict(new { error = "Only confirmed counter bookings can request cancellation" });
        try
        {
            var trip = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = tripId }, Metadata(),
                deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: request.HttpContext.RequestAborted);
            if (trip.OperatorId != operatorId || trip.Status != "SCHEDULED")
                return Results.Conflict(new { error = "Trip is no longer eligible for cancellation" });
        }
        catch (RpcException rpc) when (rpc.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
        { return Results.StatusCode(503); }
        using var check = new HttpRequestMessage(HttpMethod.Get, $"/internal/bookings/{id}/checkin-status");
        check.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
        try
        {
            using var response = await clients.CreateClient("ticket-status").SendAsync(check, request.HttpContext.RequestAborted);
            if (!response.IsSuccessStatusCode) return Results.StatusCode(503);
            using var payload = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(request.HttpContext.RequestAborted));
            if (payload.RootElement.GetProperty("any_checked_in").GetBoolean())
                return Results.Conflict(new { error = "Checked-in tickets cannot be cancelled" });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return Results.StatusCode(503); }
        var reason = input.Reason.Trim();
        var hash = Hash($"{id}|{StaffAccess.AccountId(request)}|{reason}");
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var insert = new NpgsqlCommand("""
            INSERT INTO booking_cancel_requests(booking_id,employee_id,operator_id,reason,idempotency_key,request_hash)
            VALUES (@booking,@employee,@operator,@reason,@key,@hash)
            ON CONFLICT DO NOTHING RETURNING id
            """, connection, transaction);
        insert.Parameters.AddWithValue("booking", id); insert.Parameters.AddWithValue("employee", StaffAccess.AccountId(request));
        insert.Parameters.AddWithValue("operator", operatorId!.Value); insert.Parameters.AddWithValue("reason", reason);
        insert.Parameters.AddWithValue("key", key); insert.Parameters.AddWithValue("hash", hash);
        if (await insert.ExecuteScalarAsync() is long requestId)
        {
            await OutboxInfrastructure.EnqueueAsync(connection, transaction, "booking", "booking.cancel_requested", id,
                new { request_id = requestId, booking_id = id, employee_id = StaffAccess.AccountId(request), operator_id = operatorId });
            await transaction.CommitAsync();
            return Results.Accepted($"/employee/bookings/{id}", new { request_id = requestId, status = "PENDING_REVIEW" });
        }
        await using var prior = new NpgsqlCommand("SELECT id,booking_id,employee_id,request_hash FROM booking_cancel_requests WHERE idempotency_key=@key", connection, transaction);
        prior.Parameters.AddWithValue("key", key);
        var rows = await ApiHost.ReadRows(prior);
        return rows.Count == 1 && rows[0]["booking_id"]?.ToString() == id.ToString(CultureInfo.InvariantCulture) &&
            rows[0]["employee_id"]?.ToString() == StaffAccess.AccountId(request).ToString(CultureInfo.InvariantCulture) &&
            rows[0]["request_hash"]?.ToString() == hash
            ? Results.Ok(new { request_id = rows[0]["id"], status = "PENDING_REVIEW" })
            : Results.Conflict(new { error = "Cancellation request already exists or key reused" });
    }

    private static async Task<IResult> CheckoutCore(HttpRequest request, long id, long actor, NpgsqlDataSource db, IHttpClientFactory clients)
    {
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
            var grpcCall = trip.HoldSeatsAsync(call, Metadata(), deadline: DateTime.UtcNow.AddSeconds(4), cancellationToken: token);
            var headers = await grpcCall.ResponseHeadersAsync;
            if (CorrelationContext.Current is { } expectedCorrelation &&
                (!Guid.TryParse(headers.GetValue("x-correlation-id"), out var observed) || observed != expectedCorrelation))
                throw new InvalidOperationException("Trip gRPC correlation did not match the booking request");
            reply = await grpcCall.ResponseAsync;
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
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO booking_items(booking_id,seat_code,price,passenger_name,passenger_phone)
            SELECT @booking,passenger.code,passenger.price,passenger.name,passenger.phone
            FROM unnest(@codes,@prices,@names,@phones) AS passenger(code,price,name,phone)
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("booking", bookingId);
            insert.Parameters.AddWithValue("codes", reply.Seats.Select(seat => seat.SeatCode).ToArray());
            insert.Parameters.AddWithValue("prices", reply.Seats.Select(seat => (decimal)seat.PriceVnd).ToArray());
            insert.Parameters.AddWithValue("names", reply.Seats.Select(seat => expected[seat.SeatCode].PassengerName.Trim()).ToArray());
            insert.Parameters.AddWithValue("phones", reply.Seats.Select(seat => expected[seat.SeatCode].PassengerPhone.Trim()).ToArray());
            if (await insert.ExecuteNonQueryAsync(token) != reply.Seats.Count)
                throw new InvalidOperationException("Booking item count mismatch");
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
        await using var command = db.CreateCommand("SELECT id,user_id,trip_id,total_amount,status,hold_id,hold_expires_at,created_at,version,payment_id,created_by_employee_id,operator_id FROM bookings WHERE id=@id");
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

    private static Metadata Metadata()
    {
        var metadata = new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } };
        if (CorrelationContext.Current is { } correlation) metadata.Add("x-correlation-id", correlation.ToString("D"));
        return metadata;
    }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
