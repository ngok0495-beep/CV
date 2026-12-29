using Bus.Api;
using Npgsql;

public sealed class TripOperationsInbox : IOutboxBusinessHandler
{
    public async Task ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, OutboxEnvelope message)
    {
        if (message.Source == "dispatch" && message.Type is "assignment.accepted" or "assignment.declined" or "assignment.cancelled")
        {
            var data = message.Payload;
            var trip = data.GetProperty("trip_id").GetInt64();
            var assignment = data.GetProperty("assignment_id").GetInt64();
            var driver = data.GetProperty("driver_id").GetInt64();
            var operatorId = data.GetProperty("operator_id").GetInt64();
            var vehicle = data.GetProperty("vehicle_id").GetInt64();
            var status = data.GetProperty("status").GetString()!;
            if (assignment != message.AggregateId || trip < 1 || driver < 1 || operatorId < 1 || vehicle < 1)
                throw new InvalidOperationException("Invalid assignment event");
            await using var command = new NpgsqlCommand("""
                INSERT INTO trip_assignment_snapshots(trip_id,assignment_id,driver_id,operator_id,vehicle_id,status,event_at)
                VALUES (@trip,@assignment,@driver,@operator,@vehicle,@status,@at)
                ON CONFLICT (trip_id) DO UPDATE SET assignment_id=EXCLUDED.assignment_id,driver_id=EXCLUDED.driver_id,
                    operator_id=EXCLUDED.operator_id,vehicle_id=EXCLUDED.vehicle_id,status=EXCLUDED.status,event_at=EXCLUDED.event_at
                WHERE trip_assignment_snapshots.event_at<EXCLUDED.event_at
                """, connection, transaction);
            command.Parameters.AddWithValue("trip", trip); command.Parameters.AddWithValue("assignment", assignment);
            command.Parameters.AddWithValue("driver", driver); command.Parameters.AddWithValue("operator", operatorId);
            command.Parameters.AddWithValue("vehicle", vehicle); command.Parameters.AddWithValue("status", status);
            command.Parameters.AddWithValue("at", message.OccurredAt.UtcDateTime);
            await command.ExecuteNonQueryAsync();
        }
        else if (message.Source == "booking" && message.Type == "booking.refunded")
        {
            var bookingId = long.Parse(message.Payload.GetProperty("booking_id").ToString(), System.Globalization.CultureInfo.InvariantCulture);
            var tripId = long.Parse(message.Payload.GetProperty("trip_id").ToString(), System.Globalization.CultureInfo.InvariantCulture);
            if (bookingId != message.AggregateId || bookingId < 1 || tripId < 1)
                throw new InvalidOperationException("Invalid refunded booking event");
            await using var release = new NpgsqlCommand("""
                UPDATE trip_seats AS seat SET status='AVAILABLE',booking_id=NULL
                FROM trips AS trip WHERE seat.trip_id=trip.id AND trip.id=@trip
                  AND seat.booking_id=@booking AND seat.status='BOOKED'
                  AND trip.status='SCHEDULED' AND trip.departure_time>now()
                """, connection, transaction);
            release.Parameters.AddWithValue("trip", tripId);
            release.Parameters.AddWithValue("booking", bookingId);
            await release.ExecuteNonQueryAsync();
        }
        else if (message.Source == "ticket" && message.Type is "boarding.opened" or "boarding.closed")
        {
            var trip = message.AggregateId;
            var closed = message.Type == "boarding.closed";
            await using var barrier = new NpgsqlCommand("""
                INSERT INTO trip_boarding_barriers(trip_id,opened_at,closed_at,event_at)
                VALUES (@trip,@at,@closed,@at)
                ON CONFLICT (trip_id) DO UPDATE SET
                    closed_at=CASE WHEN EXCLUDED.event_at>trip_boarding_barriers.event_at
                        THEN EXCLUDED.closed_at ELSE trip_boarding_barriers.closed_at END,
                    event_at=GREATEST(trip_boarding_barriers.event_at,EXCLUDED.event_at)
                """, connection, transaction);
            barrier.Parameters.AddWithValue("trip", trip); barrier.Parameters.AddWithValue("at", message.OccurredAt.UtcDateTime);
            barrier.Parameters.AddWithValue("closed", closed ? (object)message.OccurredAt.UtcDateTime : DBNull.Value);
            await barrier.ExecuteNonQueryAsync();
            await using var update = new NpgsqlCommand("UPDATE trips SET status='BOARDING',version=version+1 WHERE id=@trip AND status='SCHEDULED'", connection, transaction);
            update.Parameters.AddWithValue("trip", trip); await update.ExecuteNonQueryAsync();
        }
    }
}
