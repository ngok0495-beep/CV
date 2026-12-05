using System.Globalization;
using Bus.Api;
using BusBooking.Contracts.Catalog.V1;
using BusBooking.Contracts.Fleet.V1;
using Grpc.Core;
using Npgsql;

public sealed class TripSnapshotBackfill(NpgsqlDataSource db, RouteQuery.RouteQueryClient catalog,
    VehicleQuery.VehicleQueryClient fleet,
    ILogger<TripSnapshotBackfill> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessBatch(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Trip snapshot backfill batch failed"); }
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }

    private async Task ProcessBatch(CancellationToken cancellationToken)
    {
        await using var select = db.CreateCommand("""
            SELECT id, route_id, bus_id, departure_time, arrival_time FROM trips WHERE origin_city IS NULL
              AND (snapshot_backfill_attempted_at IS NULL OR snapshot_backfill_attempted_at < now() - interval '5 minutes')
            ORDER BY id LIMIT 20
            """);
        var pending = new List<(long Id, long RouteId, long BusId, DateTime Departure, DateTime Arrival)>();
        await using (var reader = await select.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken))
                pending.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2),
                    reader.GetDateTime(3), reader.GetDateTime(4)));

        foreach (var item in pending)
        {
            await using (var mark = db.CreateCommand("UPDATE trips SET snapshot_backfill_attempted_at = now() WHERE id = @id AND origin_city IS NULL"))
            {
                mark.Parameters.AddWithValue("id", item.Id);
                await mark.ExecuteNonQueryAsync(cancellationToken);
            }
            try
            {
                var metadata = new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } };
                var route = await catalog.GetRouteSnapshotAsync(new GetRouteSnapshotRequest { RouteId = item.RouteId.ToString(CultureInfo.InvariantCulture) },
                    metadata, deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: cancellationToken);
                var bus = await fleet.GetVehicleSnapshotAsync(new GetVehicleSnapshotRequest
                {
                    VehicleId = item.BusId,
                    DepartureAtUtc = item.Departure.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                    ArrivalAtUtc = item.Arrival.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                },
                    metadata, deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: cancellationToken);
                await using var connection = await db.OpenConnectionAsync(cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await using var update = new NpgsqlCommand("""
                    UPDATE trips SET origin_station_id = @origin_id, destination_station_id = @destination_id,
                        origin_city = @origin_city, destination_city = @destination_city,
                        distance_km = @distance, duration_min = @duration, route_version = @route_version,
                        operator_id = @operator_id, bus_plate = @plate, bus_version = @bus_version, snapshot_at = now()
                    WHERE id = @id AND origin_city IS NULL RETURNING *
                    """, connection, transaction);
                update.Parameters.AddWithValue("id", item.Id);
                update.Parameters.AddWithValue("origin_id", long.Parse(route.OriginStationId, CultureInfo.InvariantCulture));
                update.Parameters.AddWithValue("destination_id", long.Parse(route.DestinationStationId, CultureInfo.InvariantCulture));
                update.Parameters.AddWithValue("origin_city", route.OriginCity);
                update.Parameters.AddWithValue("destination_city", route.DestinationCity);
                update.Parameters.AddWithValue("distance", decimal.Parse(route.DistanceKm, CultureInfo.InvariantCulture));
                update.Parameters.AddWithValue("duration", route.DurationMinutes);
                update.Parameters.AddWithValue("route_version", route.Version);
                update.Parameters.AddWithValue("operator_id", bus.OperatorId);
                update.Parameters.AddWithValue("plate", bus.PlateNumber);
                update.Parameters.AddWithValue("bus_version", bus.Version);
                var rows = await ApiHost.ReadRows(update);
                if (rows.Count == 1)
                    await OutboxInfrastructure.EnqueueAsync(connection, transaction, "trip", "trips.upserted", item.Id, rows[0]);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (RpcException error) when (error.StatusCode is StatusCode.NotFound or StatusCode.FailedPrecondition or StatusCode.Unavailable or StatusCode.DeadlineExceeded)
            { logger.LogWarning("Cannot backfill trip {TripId}: route or Fleet status {Status}", item.Id, error.StatusCode); }
            catch (Exception error) when (error is FormatException or OverflowException)
            { logger.LogWarning("Cannot backfill trip {TripId}: invalid route or Fleet snapshot", item.Id); }
        }
    }
}
