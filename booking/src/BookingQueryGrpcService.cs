using System.Globalization;
using BusBooking.Contracts.Booking.V1;
using Grpc.Core;
using Npgsql;

public sealed class BookingQueryGrpcService(NpgsqlDataSource db) : BookingQuery.BookingQueryBase
{
    public override async Task<BookingSnapshotReply> GetPayableBooking(GetPayableBookingRequest request, ServerCallContext context)
    {
        RequireKey(context);
        if (request.BookingId < 1 || request.ActorId < 1) throw Error(StatusCode.InvalidArgument, "Invalid booking or actor");
        var snapshot = await Load(request.BookingId, context.CancellationToken);
        if (snapshot.UserId != request.ActorId) throw Error(StatusCode.PermissionDenied, "Booking owner mismatch");
        if (snapshot.Status != "AWAITING_PAYMENT" || snapshot.AmountVnd <= 0 || snapshot.Seats.Count == 0
            || !DateTime.TryParse(snapshot.HoldExpiresAtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var expires)
            || expires <= DateTime.UtcNow)
            throw Error(StatusCode.FailedPrecondition, "Booking is not payable");
        return snapshot;
    }

    public override async Task<BookingSnapshotReply> GetBookingSnapshot(GetBookingSnapshotRequest request, ServerCallContext context)
    {
        RequireKey(context);
        if (request.BookingId < 1) throw Error(StatusCode.InvalidArgument, "Invalid booking");
        return await Load(request.BookingId, context.CancellationToken);
    }

    private async Task<BookingSnapshotReply> Load(long id, CancellationToken token)
    {
        await using var command = db.CreateCommand("SELECT id,user_id,trip_id,status,total_amount,hold_expires_at FROM bookings WHERE id=@id");
        command.Parameters.AddWithValue("id", id);
        BookingSnapshotReply result;
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            if (!await reader.ReadAsync(token)) throw Error(StatusCode.NotFound, "Booking not found");
            result = new BookingSnapshotReply
            {
                BookingId = reader.GetInt64(0), UserId = reader.GetInt64(1), TripId = reader.GetInt64(2),
                Status = reader.GetString(3), AmountVnd = decimal.ToInt64(reader.GetDecimal(4)),
                HoldExpiresAtUtc = reader.IsDBNull(5) ? "" : reader.GetDateTime(5).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            };
        }
        await using var items = db.CreateCommand("SELECT id,seat_code,price FROM booking_items WHERE booking_id=@id ORDER BY id");
        items.Parameters.AddWithValue("id", id);
        await using var seats = await items.ExecuteReaderAsync(token);
        while (await seats.ReadAsync(token)) result.Seats.Add(new BookingSeat
        {
            BookingItemId = seats.GetInt64(0), SeatCode = seats.GetString(1),
            PriceVnd = decimal.ToInt64(seats.GetDecimal(2))
        });
        return result;
    }

    private static void RequireKey(ServerCallContext context)
    {
        var expected = Environment.GetEnvironmentVariable("INTERNAL_API_KEY")!;
        if (context.RequestHeaders.GetValue("x-api-key") != expected)
            throw Error(StatusCode.Unauthenticated, "Invalid internal key");
    }

    private static RpcException Error(StatusCode code, string message) => new(new Status(code, message));
}
