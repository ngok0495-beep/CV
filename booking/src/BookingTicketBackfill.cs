using Npgsql;

public static class BookingTicketBackfill
{
    public static async Task EnqueueAsync(NpgsqlDataSource db)
    {
        await using var command = db.CreateCommand("""
            INSERT INTO outbox_events(id,source,event_type,aggregate_id,payload)
            SELECT gen_random_uuid(),'booking','booking.confirmed',b.id,
                jsonb_build_object('booking_id',b.id,'user_id',b.user_id,'trip_id',b.trip_id,
                    'items',(SELECT coalesce(jsonb_agg(jsonb_build_object(
                        'booking_item_id',i.id,'seat_code',i.seat_code,'price',i.price,'passenger_name',i.passenger_name) ORDER BY i.id),'[]'::jsonb)
                        FROM booking_items i WHERE i.booking_id=b.id))
            FROM bookings b WHERE b.status='CONFIRMED' AND EXISTS
                (SELECT 1 FROM booking_items i WHERE i.booking_id=b.id)
                AND NOT EXISTS (SELECT 1 FROM outbox_events o WHERE o.source='booking'
                    AND o.event_type='booking.confirmed' AND o.aggregate_id=b.id)
            """);
        await command.ExecuteNonQueryAsync();
    }
}
