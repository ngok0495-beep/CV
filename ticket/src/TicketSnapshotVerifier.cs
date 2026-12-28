using BusBooking.Contracts.Booking.V1;
using Grpc.Core;
using Npgsql;

public sealed class TicketSnapshotVerifier(NpgsqlDataSource db, BookingQuery.BookingQueryClient booking,
    ILogger<TicketSnapshotVerifier> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await VerifyBatch(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Ticket snapshot verification will retry"); }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task VerifyBatch(CancellationToken token)
    {
        var pending = new List<(long Id, long BookingId, long ItemId, long UserId, long TripId, string Seat)>();
        await using (var select = db.CreateCommand("""
            SELECT id,booking_id,booking_item_id,user_id,trip_id,seat_code
            FROM tickets WHERE booking_verified_at IS NULL AND status='ISSUED' ORDER BY id LIMIT 20
            """))
        await using (var reader = await select.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token)) pending.Add((reader.GetInt64(0),reader.GetInt64(1),
                reader.GetInt64(2),reader.GetInt64(3),reader.GetInt64(4),reader.GetString(5)));
        foreach (var row in pending)
        {
            try
            {
                var snapshot = await booking.GetBookingSnapshotAsync(new GetBookingSnapshotRequest { BookingId = row.BookingId },
                    new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } },
                    deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: token);
                if (snapshot.Status != "CONFIRMED" || snapshot.UserId != row.UserId || snapshot.TripId != row.TripId
                    || !snapshot.Seats.Any(seat => seat.BookingItemId == row.ItemId && seat.SeatCode == row.Seat))
                {
                    logger.LogError("Ticket {TicketId} differs from Booking snapshot", row.Id);
                    continue;
                }
                await using var update = db.CreateCommand("UPDATE tickets SET booking_verified_at=now() WHERE id=@id AND booking_verified_at IS NULL");
                update.Parameters.AddWithValue("id", row.Id);
                await update.ExecuteNonQueryAsync(token);
            }
            catch (RpcException error) when (error.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
            { return; }
        }
    }
}
