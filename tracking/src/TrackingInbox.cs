using Bus.Api;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Npgsql;

public sealed class TrackingInbox(TripQuery.TripQueryClient trips, TrackingRouteProvider routes) : IOutboxBusinessHandler
{
    public async Task ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, OutboxEnvelope message)
    {
        if (message.Source != "trip" || message.Type is not ("trip.departed" or "trip.completed" or "trip.cancelled")) return;
        var snapshot = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = message.AggregateId },
            new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } },
            deadline: DateTime.UtcNow.AddSeconds(3));
        if (message.Type == "trip.departed" && snapshot.Status != "DEPARTED") return;
        if (message.Type != "trip.departed" || snapshot.Status is "COMPLETED" or "CANCELLED")
        {
            await using var end = new NpgsqlCommand("""
                INSERT INTO tracking_sessions(trip_id,route_id,operator_id,status,ended_at)
                VALUES (@trip,@route,@operator,'ENDED',now())
                ON CONFLICT(trip_id) DO UPDATE SET status='ENDED',next_tick_at=NULL,ended_at=now(),updated_at=now(),version=tracking_sessions.version+1
                """, connection, transaction);
            end.Parameters.AddWithValue("trip", message.AggregateId); end.Parameters.AddWithValue("route", snapshot.RouteId);
            end.Parameters.AddWithValue("operator", snapshot.OperatorId); await end.ExecuteNonQueryAsync();
            return;
        }
        await StartAsync(connection, transaction, snapshot, routes);
    }

    public static async Task StartAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        AssignmentTripSnapshot trip, TrackingRouteProvider routes)
    {
        await using var existing = new NpgsqlCommand("SELECT 1 FROM tracking_sessions WHERE trip_id=@trip", connection, transaction);
        existing.Parameters.AddWithValue("trip", trip.TripId);
        if (await existing.ExecuteScalarAsync() is not null) return;
        var plan = await routes.ResolveAsync(trip);
        var steps = int.TryParse(Environment.GetEnvironmentVariable("TRACKING_STEPS"), out var configured)
            ? Math.Clamp(configured, 6, 600) : 60;
        await using var insert = new NpgsqlCommand("""
            INSERT INTO tracking_sessions(trip_id,route_id,operator_id,status,next_tick_at,route_distance_meters,route_source,waypoint_count)
            VALUES (@trip,@route,@operator,'ACTIVE',now(),@distance,@source,@steps) ON CONFLICT(trip_id) DO NOTHING
            RETURNING trip_id
            """, connection, transaction);
        insert.Parameters.AddWithValue("trip", trip.TripId); insert.Parameters.AddWithValue("route", trip.RouteId);
        insert.Parameters.AddWithValue("operator", trip.OperatorId);
        insert.Parameters.AddWithValue("distance", plan.DistanceMeters); insert.Parameters.AddWithValue("source", plan.Source);
        insert.Parameters.AddWithValue("steps", steps);
        if (await insert.ExecuteScalarAsync() is null) return;
        for (var sequence = 1; sequence <= steps; sequence++)
        {
            var position = (double)(sequence - 1) * (plan.Points.Count - 1) / (steps - 1);
            var lower = (int)Math.Floor(position);
            var upper = Math.Min(lower + 1, plan.Points.Count - 1);
            var fraction = position - lower;
            await using var point = new NpgsqlCommand("INSERT INTO route_waypoints(trip_id,sequence,latitude,longitude) VALUES (@trip,@seq,@lat,@lon)", connection, transaction);
            point.Parameters.AddWithValue("trip", trip.TripId); point.Parameters.AddWithValue("seq", sequence);
            point.Parameters.AddWithValue("lat", plan.Points[lower].Latitude + (plan.Points[upper].Latitude - plan.Points[lower].Latitude) * fraction);
            point.Parameters.AddWithValue("lon", plan.Points[lower].Longitude + (plan.Points[upper].Longitude - plan.Points[lower].Longitude) * fraction);
            await point.ExecuteNonQueryAsync();
        }
    }
}
