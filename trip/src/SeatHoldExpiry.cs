using Npgsql;

public sealed class SeatHoldExpiry(NpgsqlDataSource db, ILogger<SeatHoldExpiry> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await db.OpenConnectionAsync(stoppingToken);
                await using var transaction = await connection.BeginTransactionAsync(stoppingToken);
                var ids = new List<Guid>();
                await using (var select = new NpgsqlCommand("SELECT id FROM seat_holds WHERE status='ACTIVE' AND expires_at<=now() ORDER BY expires_at LIMIT 50 FOR UPDATE SKIP LOCKED", connection, transaction))
                await using (var reader = await select.ExecuteReaderAsync(stoppingToken))
                    while (await reader.ReadAsync(stoppingToken)) ids.Add(reader.GetGuid(0));
                foreach (var id in ids)
                {
                    await using var seats = new NpgsqlCommand("UPDATE trip_seats SET status='AVAILABLE',hold_id=NULL WHERE hold_id=@hold AND status='HELD'", connection, transaction);
                    seats.Parameters.AddWithValue("hold", id);
                    await seats.ExecuteNonQueryAsync(stoppingToken);
                    await using var hold = new NpgsqlCommand("UPDATE seat_holds SET status='EXPIRED' WHERE id=@hold AND status='ACTIVE'", connection, transaction);
                    hold.Parameters.AddWithValue("hold", id);
                    await hold.ExecuteNonQueryAsync(stoppingToken);
                }
                await transaction.CommitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Seat hold expiry batch failed"); }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
