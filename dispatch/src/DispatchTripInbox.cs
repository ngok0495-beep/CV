using Bus.Api;
using Npgsql;

public sealed class DispatchTripInbox : IOutboxBusinessHandler
{
    public async Task ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, OutboxEnvelope message)
    {
        if (message.Source == "trip" && message.Type == "trip.cancelled")
        {
            var tripId = message.AggregateId;
            await using var cancelled = new NpgsqlCommand("""
                UPDATE trip_assignments SET status='CANCELLED'
                WHERE trip_id=@trip AND status IN ('ASSIGNED','ACCEPTED')
                RETURNING id,driver_id,vehicle_id,operator_id
                """, connection, transaction);
            cancelled.Parameters.AddWithValue("trip", tripId);
            var rows = await ApiHost.ReadRows(cancelled);
            foreach (var row in rows)
            {
                var assignmentId = long.Parse(row["id"]!.ToString()!, System.Globalization.CultureInfo.InvariantCulture);
                await using (var releaseCancelled = new NpgsqlCommand("UPDATE resource_reservations SET active=false WHERE assignment_id=@id AND active", connection, transaction))
                { releaseCancelled.Parameters.AddWithValue("id", assignmentId); await releaseCancelled.ExecuteNonQueryAsync(); }
                await OutboxInfrastructure.EnqueueAsync(connection, transaction, "dispatch", "assignment.cancelled", assignmentId,
                    new { assignment_id = assignmentId, trip_id = tripId, driver_id = row["driver_id"],
                        vehicle_id = row["vehicle_id"], operator_id = row["operator_id"], status = "CANCELLED" });
            }
            return;
        }
        if (message.Source != "trip" || message.Type != "trip.completed") return;
        var trip = message.Payload.GetProperty("trip_id").GetInt64();
        var assignment = message.Payload.GetProperty("assignment_id").GetInt64();
        if (trip != message.AggregateId || trip < 1 || assignment < 1)
            throw new InvalidOperationException("Invalid trip completion event");
        await using var command = new NpgsqlCommand("""
            UPDATE trip_assignments SET status='COMPLETED'
            WHERE id=@assignment AND trip_id=@trip AND status='ACCEPTED'
            RETURNING id
            """, connection, transaction);
        command.Parameters.AddWithValue("assignment", assignment); command.Parameters.AddWithValue("trip", trip);
        if (await command.ExecuteScalarAsync() is not long) return;
        await using var release = new NpgsqlCommand("UPDATE resource_reservations SET active=false WHERE assignment_id=@assignment AND active", connection, transaction);
        release.Parameters.AddWithValue("assignment", assignment); await release.ExecuteNonQueryAsync();
        await using var history = new NpgsqlCommand("INSERT INTO assignment_history(assignment_id,from_status,to_status,actor_id) VALUES (@assignment,'ACCEPTED','COMPLETED',0)", connection, transaction);
        history.Parameters.AddWithValue("assignment", assignment); await history.ExecuteNonQueryAsync();
    }
}
