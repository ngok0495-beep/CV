using BusBooking.Contracts.Trip.V1;
using Npgsql;

public sealed class BookingHoldReconciler(NpgsqlDataSource db, SeatReservation.SeatReservationClient trip,
    ILogger<BookingHoldReconciler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var pending = new List<(long Id, Guid? Correlation)>();
                await using (var command = db.CreateCommand("""
                    SELECT booking_id,correlation_id FROM booking_saga_states
                    WHERE state='PENDING_HOLD' AND next_retry_at<=now()
                    ORDER BY next_retry_at,booking_id LIMIT 20
                    """))
                await using (var reader = await command.ExecuteReaderAsync(stoppingToken))
                    while (await reader.ReadAsync(stoppingToken)) pending.Add((reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetGuid(1)));
                foreach (var item in pending)
                    try { using var correlation = Bus.Api.CorrelationContext.Begin(item.Correlation); await BookingCommands.ProgressAsync(db, trip, item.Id, stoppingToken); }
                    catch (Exception error) { logger.LogWarning(error, "Booking {BookingId} hold retry failed", item.Id); }

                var expired = new List<(long Id, Guid Operation)>();
                await using (var command = db.CreateCommand("""
                    SELECT b.id,s.operation_id FROM bookings b
                    JOIN booking_saga_states s ON s.booking_id=b.id
                    WHERE b.status='AWAITING_PAYMENT'
                      AND (b.hold_expires_at<=now() OR s.next_retry_at<=now())
                    ORDER BY s.next_retry_at LIMIT 20
                    """))
                await using (var reader = await command.ExecuteReaderAsync(stoppingToken))
                    while (await reader.ReadAsync(stoppingToken)) expired.Add((reader.GetInt64(0), reader.GetGuid(1)));
                foreach (var item in expired)
                    try { await BookingCommands.ReconcileExpiryAsync(db, trip, item.Id, item.Operation, stoppingToken); }
                    catch (Exception error) { logger.LogWarning(error, "Booking {BookingId} expiry reconciliation failed", item.Id); }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Booking hold reconciliation batch failed"); }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
