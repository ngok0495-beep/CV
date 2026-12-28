using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bus.Api;
using Npgsql;

public sealed class TicketBookingInbox : IOutboxBusinessHandler
{
    private static string Secret => Environment.GetEnvironmentVariable("TICKET_QR_SECRET")
        is { Length: >= 32 } value ? value : throw new InvalidOperationException("TICKET_QR_SECRET must have at least 32 characters");

    public static string Token(long ticketId) => Convert.ToHexString(HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes($"ticket:{ticketId}"))).ToLowerInvariant();
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public async Task ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, OutboxEnvelope message)
    {
        if (message.Source != "booking" || message.Type is not ("booking.confirmed" or "booking.refunded")) return;
        var payload = message.Payload;
        var bookingId = long.Parse(payload.GetProperty("booking_id").ToString(), CultureInfo.InvariantCulture);
        if (bookingId != message.AggregateId || bookingId < 1)
            throw new InvalidOperationException("Invalid booking event");
        await using (var guard = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@booking)", connection, transaction))
        {
            guard.Parameters.AddWithValue("booking", bookingId);
            await guard.ExecuteNonQueryAsync();
        }
        if (message.Type == "booking.refunded")
        {
            await using var mark = new NpgsqlCommand("INSERT INTO refunded_bookings(booking_id) VALUES (@booking) ON CONFLICT DO NOTHING", connection, transaction);
            mark.Parameters.AddWithValue("booking", bookingId);
            await mark.ExecuteNonQueryAsync();
            await using var voidTickets = new NpgsqlCommand("UPDATE tickets SET status='VOIDED' WHERE booking_id=@booking AND status<>'VOIDED'", connection, transaction);
            voidTickets.Parameters.AddWithValue("booking", bookingId);
            await voidTickets.ExecuteNonQueryAsync();
            return;
        }
        await using (var refunded = new NpgsqlCommand("SELECT 1 FROM refunded_bookings WHERE booking_id=@booking", connection, transaction))
        {
            refunded.Parameters.AddWithValue("booking", bookingId);
            if (await refunded.ExecuteScalarAsync() is not null) return;
        }
        var userId = long.Parse(payload.GetProperty("user_id").ToString(), CultureInfo.InvariantCulture);
        var tripId = long.Parse(payload.GetProperty("trip_id").ToString(), CultureInfo.InvariantCulture);
        var items = payload.GetProperty("items");
        if (bookingId != message.AggregateId || bookingId < 1 || userId < 1 || tripId < 1
            || items.ValueKind != System.Text.Json.JsonValueKind.Array || items.GetArrayLength() is < 1 or > 4)
            throw new InvalidOperationException("Invalid confirmed booking event");
        foreach (var item in items.EnumerateArray())
        {
            var itemId = long.Parse(item.GetProperty("booking_item_id").ToString(), CultureInfo.InvariantCulture);
            var seatCode = item.GetProperty("seat_code").GetString()!;
            var passengerName = item.TryGetProperty("passenger_name", out var nameElement) ? nameElement.GetString() : null;
            if (itemId < 1 || string.IsNullOrWhiteSpace(seatCode) || seatCode.Length > 20)
                throw new InvalidOperationException("Invalid booking item in confirmed event");
            await using var insert = new NpgsqlCommand("""
                INSERT INTO tickets(booking_id,booking_item_id,user_id,trip_id,seat_code,passenger_name)
                VALUES (@booking,@item,@user,@trip,@seat,@name)
                ON CONFLICT (booking_item_id) DO NOTHING RETURNING id
                """, connection, transaction);
            insert.Parameters.AddWithValue("booking", bookingId);
            insert.Parameters.AddWithValue("item", itemId);
            insert.Parameters.AddWithValue("user", userId);
            insert.Parameters.AddWithValue("trip", tripId);
            insert.Parameters.AddWithValue("seat", seatCode);
            insert.Parameters.AddWithValue("name", (object?)passengerName ?? DBNull.Value);
            var created = await insert.ExecuteScalarAsync();
            if (created is long ticketId)
            {
                await using var setHash = new NpgsqlCommand("UPDATE tickets SET qr_token_hash=@hash WHERE id=@id", connection, transaction);
                setHash.Parameters.AddWithValue("hash", Hash(Token(ticketId)));
                setHash.Parameters.AddWithValue("id", ticketId);
                await setHash.ExecuteNonQueryAsync();
                await OutboxInfrastructure.EnqueueAsync(connection, transaction, "ticket", "ticket.issued", ticketId,
                    new { ticket_id = ticketId, booking_id = bookingId, booking_item_id = itemId,
                        user_id = userId, trip_id = tripId, seat_code = seatCode });
            }
            else
            {
                await using var prior = new NpgsqlCommand("""
                    SELECT booking_id,user_id,trip_id,seat_code,passenger_name FROM tickets WHERE booking_item_id=@item
                    """, connection, transaction);
                prior.Parameters.AddWithValue("item", itemId);
                await using var reader = await prior.ExecuteReaderAsync();
                if (!await reader.ReadAsync() || reader.GetInt64(0) != bookingId || reader.GetInt64(1) != userId
                    || reader.GetInt64(2) != tripId || reader.GetString(3) != seatCode)
                    throw new InvalidOperationException("Booking item was already ticketed with different identity");
                if (reader.IsDBNull(4) && !string.IsNullOrEmpty(passengerName))
                {
                    await reader.DisposeAsync();
                    await using var backfillName = new NpgsqlCommand("UPDATE tickets SET passenger_name=@name WHERE booking_item_id=@item AND passenger_name IS NULL", connection, transaction);
                    backfillName.Parameters.AddWithValue("name", passengerName);
                    backfillName.Parameters.AddWithValue("item", itemId);
                    await backfillName.ExecuteNonQueryAsync();
                }
            }
        }
    }
}
