using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Microsoft.AspNetCore.SignalR;
using Npgsql;

public sealed class SimulationWorker(NpgsqlDataSource db, TripQuery.TripQueryClient trips,
    IHubContext<TrackingHub> hub, TrackingAccess access, ILogger<SimulationWorker> logger) : BackgroundService
{
    private DateTimeOffset lastCleanup = DateTimeOffset.MinValue;
    public static readonly int IntervalSeconds = int.TryParse(Environment.GetEnvironmentVariable("TRACKING_UPDATE_INTERVAL_SECONDS"), out var seconds)
        ? Math.Clamp(seconds, 1, 60) : 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (DateTimeOffset.UtcNow - lastCleanup > TimeSpan.FromHours(1))
                {
                    await using var cleanup = db.CreateCommand("DELETE FROM vehicle_locations WHERE simulated_at < now() - interval '7 days'");
                    await cleanup.ExecuteNonQueryAsync(stoppingToken);
                    lastCleanup = DateTimeOffset.UtcNow;
                }
                await TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Tracking tick failed"); }
            await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
        }
    }

    private async Task TickAsync(CancellationToken token)
    {
        await using var ids = db.CreateCommand("SELECT trip_id FROM tracking_sessions WHERE status='ACTIVE' AND next_tick_at<=now() ORDER BY next_tick_at LIMIT 20");
        var tripsDue = new List<long>();
        await using (var reader = await ids.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token)) tripsDue.Add(reader.GetInt64(0));
        foreach (var tripId in tripsDue)
        {
            AssignmentTripSnapshot snapshot;
            try { snapshot = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = tripId },
                new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } },
                deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: token); }
            catch (RpcException error) { logger.LogWarning(error, "Trip status unavailable for {TripId}", tripId); continue; }
            await using var connection = await db.OpenConnectionAsync(token);
            await using var transaction = await connection.BeginTransactionAsync(token);
            await using var lockRow = new NpgsqlCommand("SELECT status,current_sequence,route_distance_meters,route_source,waypoint_count FROM tracking_sessions WHERE trip_id=@id FOR UPDATE SKIP LOCKED", connection, transaction);
            lockRow.Parameters.AddWithValue("id", tripId);
            string? status = null; int current = 0, routeDistance = 0, waypointCount = 6; string routeSource = "DEMO_FIXED";
            await using (var reader = await lockRow.ExecuteReaderAsync(token))
                if (await reader.ReadAsync(token)) { status = reader.GetString(0); current = reader.GetInt32(1);
                    routeDistance = reader.GetInt32(2); routeSource = reader.GetString(3); waypointCount = reader.GetInt32(4); }
            if (status != "ACTIVE") continue;
            if (snapshot.Status != "DEPARTED")
            {
                if (snapshot.Status is "COMPLETED" or "CANCELLED")
                {
                    await using var end = new NpgsqlCommand("UPDATE tracking_sessions SET status='ENDED',ended_at=now(),next_tick_at=NULL,updated_at=now(),version=version+1 WHERE trip_id=@id", connection, transaction);
                    end.Parameters.AddWithValue("id", tripId); await end.ExecuteNonQueryAsync(token);
                    await transaction.CommitAsync(token);
                }
                continue;
            }
            await using var point = new NpgsqlCommand("SELECT sequence,latitude,longitude FROM route_waypoints WHERE trip_id=@id AND sequence>@current ORDER BY sequence LIMIT 1", connection, transaction);
            point.Parameters.AddWithValue("id", tripId); point.Parameters.AddWithValue("current", current);
            int sequence; double latitude, longitude;
            await using (var reader = await point.ExecuteReaderAsync(token))
            {
                if (!await reader.ReadAsync(token))
                {
                    await reader.DisposeAsync();
                    await using var end = new NpgsqlCommand("UPDATE tracking_sessions SET status='ENDED',ended_at=now(),next_tick_at=NULL,updated_at=now(),version=version+1 WHERE trip_id=@id", connection, transaction);
                    end.Parameters.AddWithValue("id", tripId); await end.ExecuteNonQueryAsync(token);
                    await transaction.CommitAsync(token); continue;
                }
                sequence = reader.GetInt32(0); latitude = reader.GetDouble(1); longitude = reader.GetDouble(2);
            }
            await using var insert = new NpgsqlCommand("INSERT INTO vehicle_locations(trip_id,sequence,latitude,longitude) VALUES (@id,@seq,@lat,@lon) RETURNING simulated_at", connection, transaction);
            insert.Parameters.AddWithValue("id", tripId); insert.Parameters.AddWithValue("seq", sequence);
            insert.Parameters.AddWithValue("lat", latitude); insert.Parameters.AddWithValue("lon", longitude);
            var simulatedAt = (DateTime)(await insert.ExecuteScalarAsync(token))!;
            var ended = sequence >= waypointCount;
            await using var update = new NpgsqlCommand("""
                UPDATE tracking_sessions SET current_sequence=@seq,progress_percent=@progress,
                    status=CASE WHEN @ended THEN 'ENDED' ELSE 'ACTIVE' END,
                    ended_at=CASE WHEN @ended THEN now() ELSE NULL END,
                    next_tick_at=CASE WHEN @ended THEN NULL ELSE now()+@interval END,
                    updated_at=now(),version=version+1 WHERE trip_id=@id
                """, connection, transaction);
            update.Parameters.AddWithValue("id", tripId); update.Parameters.AddWithValue("seq", sequence);
            update.Parameters.AddWithValue("progress", Math.Round(sequence * 100m / waypointCount, 2)); update.Parameters.AddWithValue("ended", ended);
            update.Parameters.AddWithValue("interval", TimeSpan.FromSeconds(IntervalSeconds));
            await update.ExecuteNonQueryAsync(token);
            await transaction.CommitAsync(token);
            await TrackingHub.RevokeChangedAsync(tripId, access, hub);
            await hub.Clients.Group(TrackingHub.Group(tripId)).SendAsync("LocationUpdated", new
            { tripId, sequence, latitude, longitude, simulatedAt, status = ended ? "ENDED" : "ACTIVE",
                progressPercent = Math.Round(sequence * 100m / waypointCount, 2),
                routeDistanceMeters = routeDistance, distanceTraveledMeters = (int)Math.Round(routeDistance * sequence / (double)waypointCount),
                routeSource, isSimulated = true }, token);
        }
    }
}
