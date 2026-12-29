using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Npgsql;

public sealed class SeatReservationGrpcService(NpgsqlDataSource db, SeatRedisLock seatLock) : SeatReservation.SeatReservationBase
{
    private static readonly TimeSpan HoldTtl = TripSalePolicy.HoldDuration;

    public override async Task<HoldReply> HoldSeats(HoldSeatsRequest request, ServerCallContext context)
    {
        RequireKey(context);
        if (!Guid.TryParse(request.OperationId, out var operationId) || operationId == Guid.Empty
            || !long.TryParse(request.BookingId, NumberStyles.None, CultureInfo.InvariantCulture, out var bookingId) || bookingId < 1
            || !long.TryParse(request.TripId, NumberStyles.None, CultureInfo.InvariantCulture, out var tripId) || tripId < 1
            || request.SeatCodes.Count is < 1 or > 4
            || request.SeatCodes.Any(code => string.IsNullOrWhiteSpace(code) || code.Length > 20)
            || request.SeatCodes.Distinct(StringComparer.Ordinal).Count() != request.SeatCodes.Count)
            throw Rpc(StatusCode.InvalidArgument, "Invalid hold request");

        var codes = request.SeatCodes.Order(StringComparer.Ordinal).ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{bookingId}|{tripId}|{string.Join('|', codes)}"))).ToLowerInvariant();
        await using var lease = await seatLock.AcquireAsync(tripId, codes, context.CancellationToken);
        await using var connection = await db.OpenConnectionAsync(context.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(context.CancellationToken);
        await using (var advisory = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@id, 0))", connection, transaction))
        {
            advisory.Parameters.AddWithValue("id", operationId.ToString("N"));
            await advisory.ExecuteNonQueryAsync(context.CancellationToken);
        }

        await using (var existing = new NpgsqlCommand("SELECT request_hash FROM seat_holds WHERE operation_id = @operation", connection, transaction))
        {
            existing.Parameters.AddWithValue("operation", operationId);
            var previousHash = (string?)await existing.ExecuteScalarAsync(context.CancellationToken);
            if (previousHash is not null)
            {
                if (previousHash.Trim() != hash) throw Rpc(StatusCode.AlreadyExists, "Operation id belongs to another request");
                await ExpireIfDue(connection, transaction, operationId, context.CancellationToken);
                var previous = await ReadReply(connection, transaction, operationId, context.CancellationToken);
                await transaction.CommitAsync(context.CancellationToken);
                return previous!;
            }
        }

        DateTime departureAt;
        await using (var trip = new NpgsqlCommand("""
            SELECT t.status,t.departure_time,
                   EXISTS (SELECT 1 FROM trip_assignment_snapshots a
                           WHERE a.trip_id=t.id AND a.status='ACCEPTED'
                             AND a.vehicle_id=t.bus_id AND a.operator_id=t.operator_id)
            FROM trips t WHERE t.id=@trip FOR SHARE OF t
            """, connection, transaction))
        {
            trip.Parameters.AddWithValue("trip", tripId);
            await using var reader = await trip.ExecuteReaderAsync(context.CancellationToken);
            if (!await reader.ReadAsync(context.CancellationToken)) throw Rpc(StatusCode.NotFound, "Trip not found");
            departureAt = reader.GetDateTime(1);
            if (reader.GetString(0) != "SCHEDULED" || (TripSalePolicy.RequiresAcceptedAssignment && !reader.GetBoolean(2))
                || departureAt <= DateTime.UtcNow.Add(HoldTtl))
                throw Rpc(StatusCode.FailedPrecondition, "Trip is not open for holding seats");
        }

        var prices = new Dictionary<string, long>(StringComparer.Ordinal);
        await using (var seats = new NpgsqlCommand("SELECT seat_code, price, status FROM trip_seats WHERE trip_id=@trip AND seat_code=ANY(@codes) ORDER BY seat_code FOR UPDATE", connection, transaction))
        {
            seats.Parameters.AddWithValue("trip", tripId);
            seats.Parameters.AddWithValue("codes", codes);
            await using var reader = await seats.ExecuteReaderAsync(context.CancellationToken);
            while (await reader.ReadAsync(context.CancellationToken))
            {
                var price = reader.GetDecimal(1);
                if (reader.GetString(2) != "AVAILABLE" || price <= 0 || price != decimal.Truncate(price) || price > long.MaxValue)
                    throw Rpc(StatusCode.FailedPrecondition, "Seat is unavailable or has invalid price");
                prices.Add(reader.GetString(0), (long)price);
            }
        }
        if (prices.Count != codes.Length) throw Rpc(StatusCode.FailedPrecondition, "Seat is unavailable");
        var total = prices.Values.Sum();
        if (total > 9_999_999_999L) throw Rpc(StatusCode.FailedPrecondition, "Hold total exceeds Booking amount limit");
        var holdId = Guid.NewGuid();
        var expiresAt = DateTime.UtcNow.Add(HoldTtl);
        if (expiresAt >= departureAt) throw Rpc(StatusCode.FailedPrecondition, "Trip departure is too close");
        try
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO seat_holds(id,operation_id,booking_id,trip_id,request_hash,status,total_vnd,expires_at)
                VALUES (@id,@operation,@booking,@trip,@hash,'ACTIVE',@total,@expires)
                """, connection, transaction);
            insert.Parameters.AddWithValue("id", holdId);
            insert.Parameters.AddWithValue("operation", operationId);
            insert.Parameters.AddWithValue("booking", bookingId);
            insert.Parameters.AddWithValue("trip", tripId);
            insert.Parameters.AddWithValue("hash", hash);
            insert.Parameters.AddWithValue("total", total);
            insert.Parameters.AddWithValue("expires", expiresAt);
            await insert.ExecuteNonQueryAsync(context.CancellationToken);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation)
        { throw Rpc(StatusCode.AlreadyExists, "Booking already has a hold"); }
        await using (var items = new NpgsqlCommand("""
            INSERT INTO seat_hold_items(hold_id,seat_code,price_vnd)
            SELECT @hold,seat.code,seat.price
            FROM unnest(@codes,@prices) AS seat(code,price)
            """, connection, transaction))
        {
            items.Parameters.AddWithValue("hold", holdId);
            items.Parameters.AddWithValue("codes", codes);
            items.Parameters.AddWithValue("prices", codes.Select(code => prices[code]).ToArray());
            if (await items.ExecuteNonQueryAsync(context.CancellationToken) != codes.Length)
                throw Rpc(StatusCode.Internal, "Hold item count mismatch");
        }
        await using (var update = new NpgsqlCommand("UPDATE trip_seats SET status='HELD', hold_id=@hold WHERE trip_id=@trip AND seat_code=ANY(@codes) AND status='AVAILABLE'", connection, transaction))
        {
            update.Parameters.AddWithValue("hold", holdId);
            update.Parameters.AddWithValue("trip", tripId);
            update.Parameters.AddWithValue("codes", codes);
            if (await update.ExecuteNonQueryAsync(context.CancellationToken) != codes.Length)
                throw Rpc(StatusCode.FailedPrecondition, "Seat became unavailable");
        }
        var reply = await ReadReply(connection, transaction, operationId, context.CancellationToken);
        await transaction.CommitAsync(context.CancellationToken);
        return reply!;
    }

    public override async Task<HoldReply> GetHoldStatus(GetHoldStatusRequest request, ServerCallContext context)
    {
        RequireKey(context);
        if (!Guid.TryParse(request.OperationId, out var operationId) || operationId == Guid.Empty)
            throw Rpc(StatusCode.InvalidArgument, "Invalid operation id");
        await using var connection = await db.OpenConnectionAsync(context.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(context.CancellationToken);
        await ExpireIfDue(connection, transaction, operationId, context.CancellationToken);
        var reply = await ReadReply(connection, transaction, operationId, context.CancellationToken);
        if (reply is null) throw Rpc(StatusCode.NotFound, "Hold not found");
        await transaction.CommitAsync(context.CancellationToken);
        return reply;
    }

    public override Task<HoldReply> ReleaseHold(ChangeHoldRequest request, ServerCallContext context)
        => ChangeHold(request, context, commit: false);

    public override Task<HoldReply> CommitHold(ChangeHoldRequest request, ServerCallContext context)
        => ChangeHold(request, context, commit: true);

    private async Task<HoldReply> ChangeHold(ChangeHoldRequest request, ServerCallContext context, bool commit)
    {
        RequireKey(context);
        if (!Guid.TryParse(request.OperationId, out var operationId) || !Guid.TryParse(request.HoldId, out var holdId)
            || !long.TryParse(request.BookingId, NumberStyles.None, CultureInfo.InvariantCulture, out var bookingId) || bookingId < 1)
            throw Rpc(StatusCode.InvalidArgument, "Invalid hold identity");
        await using var connection = await db.OpenConnectionAsync(context.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(context.CancellationToken);
        if (commit)
        {
            await using var trip = new NpgsqlCommand("""
                SELECT t.status,EXISTS (SELECT 1 FROM trip_assignment_snapshots a
                                        WHERE a.trip_id=t.id AND a.status='ACCEPTED'
                                          AND a.vehicle_id=t.bus_id AND a.operator_id=t.operator_id)
                FROM trips t JOIN seat_holds h ON h.trip_id=t.id
                WHERE h.operation_id=@operation FOR SHARE OF t
                """, connection, transaction);
            trip.Parameters.AddWithValue("operation", operationId);
            await using var tripReader = await trip.ExecuteReaderAsync(context.CancellationToken);
            if (!await tripReader.ReadAsync(context.CancellationToken))
                throw Rpc(StatusCode.NotFound, "Hold trip not found");
            if (tripReader.GetString(0) != "SCHEDULED" || (TripSalePolicy.RequiresAcceptedAssignment && !tripReader.GetBoolean(1)))
                throw Rpc(StatusCode.FailedPrecondition, "Trip is no longer open for seat commit");
        }
        await using (var locked = new NpgsqlCommand("SELECT id,booking_id,status,expires_at FROM seat_holds WHERE operation_id=@operation FOR UPDATE", connection, transaction))
        {
            locked.Parameters.AddWithValue("operation", operationId);
            await using var reader = await locked.ExecuteReaderAsync(context.CancellationToken);
            if (!await reader.ReadAsync(context.CancellationToken)) throw Rpc(StatusCode.NotFound, "Hold not found");
            if (reader.GetGuid(0) != holdId || reader.GetInt64(1) != bookingId)
                throw Rpc(StatusCode.PermissionDenied, "Hold identity mismatch");
            var status = reader.GetString(2);
            var expired = reader.GetDateTime(3) <= DateTime.UtcNow;
            if (commit && status != "COMMITTED" && (status is "RELEASED" or "EXPIRED" || expired))
                throw Rpc(StatusCode.FailedPrecondition, "Hold is no longer active");
            if (!commit && status == "COMMITTED") throw Rpc(StatusCode.FailedPrecondition, "Hold is already committed");
            if (status != "ACTIVE")
            {
                await reader.DisposeAsync();
                var prior = await ReadReply(connection, transaction, operationId, context.CancellationToken);
                await transaction.CommitAsync(context.CancellationToken);
                return prior!;
            }
            await reader.DisposeAsync();
            var nextStatus = expired ? "EXPIRED" : commit ? "COMMITTED" : "RELEASED";
            await using var seats = new NpgsqlCommand(commit && !expired
                ? "UPDATE trip_seats SET status='BOOKED',hold_id=NULL,booking_id=@booking WHERE hold_id=@hold AND status='HELD'"
                : "UPDATE trip_seats SET status='AVAILABLE',hold_id=NULL,booking_id=NULL WHERE hold_id=@hold AND status='HELD'", connection, transaction);
            seats.Parameters.AddWithValue("hold", holdId);
            seats.Parameters.AddWithValue("booking", bookingId);
            await seats.ExecuteNonQueryAsync(context.CancellationToken);
            await using var update = new NpgsqlCommand("UPDATE seat_holds SET status=@status WHERE id=@hold", connection, transaction);
            update.Parameters.AddWithValue("status", nextStatus);
            update.Parameters.AddWithValue("hold", holdId);
            await update.ExecuteNonQueryAsync(context.CancellationToken);
        }
        var reply = await ReadReply(connection, transaction, operationId, context.CancellationToken);
        await transaction.CommitAsync(context.CancellationToken);
        return reply!;
    }

    private static async Task ExpireIfDue(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid operationId, CancellationToken token)
    {
        await using var update = new NpgsqlCommand("UPDATE seat_holds SET status='EXPIRED' WHERE operation_id=@operation AND status='ACTIVE' AND expires_at <= now() RETURNING id", connection, transaction);
        update.Parameters.AddWithValue("operation", operationId);
        var id = await update.ExecuteScalarAsync(token);
        if (id is Guid holdId)
        {
            await using var seats = new NpgsqlCommand("UPDATE trip_seats SET status='AVAILABLE',hold_id=NULL WHERE hold_id=@hold AND status='HELD'", connection, transaction);
            seats.Parameters.AddWithValue("hold", holdId);
            await seats.ExecuteNonQueryAsync(token);
        }
    }

    private static async Task<HoldReply?> ReadReply(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid operationId, CancellationToken token)
    {
        await using var command = new NpgsqlCommand("""
            SELECT h.id,h.booking_id,h.trip_id,h.status,h.expires_at,h.total_vnd,i.seat_code,i.price_vnd
            FROM seat_holds h LEFT JOIN seat_hold_items i ON i.hold_id=h.id
            WHERE h.operation_id=@operation ORDER BY i.seat_code
            """, connection, transaction);
        command.Parameters.AddWithValue("operation", operationId);
        await using var reader = await command.ExecuteReaderAsync(token);
        HoldReply? reply = null;
        while (await reader.ReadAsync(token))
        {
            reply ??= new HoldReply
            {
                OperationId = operationId.ToString(), HoldId = reader.GetGuid(0).ToString(),
                BookingId = reader.GetInt64(1).ToString(CultureInfo.InvariantCulture),
                TripId = reader.GetInt64(2).ToString(CultureInfo.InvariantCulture),
                Status = reader.GetString(3), ExpiresAtUtc = reader.GetDateTime(4).ToString("O", CultureInfo.InvariantCulture),
                TotalVnd = reader.GetInt64(5)
            };
            if (!reader.IsDBNull(6)) reply.Seats.Add(new HeldSeat { SeatCode = reader.GetString(6), PriceVnd = reader.GetInt64(7) });
        }
        return reply;
    }

    private static void RequireKey(ServerCallContext context)
    {
        var supplied = context.RequestHeaders.FirstOrDefault(header => header.Key == "x-api-key")?.Value;
        var expected = Environment.GetEnvironmentVariable("INTERNAL_API_KEY");
        if (string.IsNullOrEmpty(expected) || supplied != expected) throw Rpc(StatusCode.Unauthenticated, "Service credential required");
    }

    private static RpcException Rpc(StatusCode code, string detail) => new(new Status(code, detail));
}
