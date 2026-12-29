using System.Text.Json;
using System.Globalization;
using Bus.Api;
using Npgsql;
using NpgsqlTypes;

public sealed class ReportingInbox : IOutboxBusinessHandler
{
    public async Task ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, OutboxEnvelope message)
    {
        var fact = Normalize(message);
        if (fact is null) return;
        await using var insert = new NpgsqlCommand("""
            INSERT INTO reporting_events(id,source,event_type,aggregate_id,occurred_at,fact)
            VALUES (@id,@source,@type,@aggregate,@at,@fact) ON CONFLICT DO NOTHING RETURNING id
            """, connection, transaction);
        insert.Parameters.AddWithValue("id", message.Id);
        insert.Parameters.AddWithValue("source", message.Source);
        insert.Parameters.AddWithValue("type", message.Type);
        insert.Parameters.AddWithValue("aggregate", message.AggregateId);
        insert.Parameters.AddWithValue("at", message.OccurredAt.UtcDateTime);
        insert.Parameters.Add(new NpgsqlParameter("fact", NpgsqlDbType.Jsonb) { Value = fact.Value.GetRawText() });
        if (await insert.ExecuteScalarAsync() is null) return;
        await ProjectAsync(connection, transaction, message.Id, message.Type, message.AggregateId, message.OccurredAt, fact.Value);
        await using var bump = new NpgsqlCommand("UPDATE reporting_projection_version SET version=version+1 WHERE id=1",connection,transaction);
        await bump.ExecuteNonQueryAsync();
    }

    public static JsonElement? Normalize(OutboxEnvelope message)
    {
        var p = message.Payload;
        return (message.Source, message.Type) switch
        {
            ("booking", "bookings.upserted") => JsonSerializer.SerializeToElement(new
            {
                trip_id = Number(p, "trip_id"), operator_id = OptionalNumber(p, "operator_id"),
                employee_id = OptionalNumber(p, "created_by_employee_id"),
                amount = Money(p, "total_amount"), status = String(p, "status"),
                created_at = Date(p, "created_at")
            }),
            ("payment", "payment.succeeded" or "payment.refunded") => JsonSerializer.SerializeToElement(new
            {
                booking_id = Number(p, "booking_id"), amount = Money(p, "amount"),
                currency = String(p, "currency"), status = message.Type == "payment.refunded" ? "REFUNDED" : "SUCCEEDED",
                paid_at = OptionalDate(p, "paid_at"),
                refunded_amount = message.Type == "payment.refunded"
                    ? p.TryGetProperty("refunded_amount", out _) ? Money(p, "refunded_amount") : Money(p, "amount") : 0m
            }),
            ("ticket", "ticket.issued") => JsonSerializer.SerializeToElement(new
            {
                booking_id = Number(p, "booking_id"), trip_id = Number(p, "trip_id")
            }),
            ("ticket", "ticket.checked_in") => JsonSerializer.SerializeToElement(new
            {
                trip_id = Number(p, "trip_id"), employee_id = Number(p, "employee_id"),
                operator_id = Number(p, "operator_id"), shift_id = Number(p, "shift_id")
            }),
            ("employee", "shift.clocked_in" or "shift.clocked_out") => JsonSerializer.SerializeToElement(new
            {
                employee_id = Number(p, "employee_id"), operator_id = Number(p, "operator_id")
            }),
            _ => null
        };
    }

    public static async Task ProjectAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid id, string type, long aggregate, DateTimeOffset at, JsonElement fact)
    {
        string sql = type switch
        {
            "bookings.upserted" => """
                INSERT INTO reporting_bookings(booking_id,trip_id,operator_id,employee_id,amount,status,created_at,event_at,event_id)
                VALUES (@aggregate,@trip,@operator,@employee,@amount,@status,@created,@at,@id)
                ON CONFLICT (booking_id) DO UPDATE SET trip_id=excluded.trip_id,operator_id=excluded.operator_id,
                employee_id=excluded.employee_id,amount=excluded.amount,status=excluded.status,
                created_at=excluded.created_at,event_at=excluded.event_at,event_id=excluded.event_id
                WHERE (reporting_bookings.event_at,reporting_bookings.event_id)<(excluded.event_at,excluded.event_id)
                """,
            "payment.succeeded" or "payment.refunded" => """
                INSERT INTO reporting_payments(payment_id,booking_id,amount,currency,status,paid_at,refunded_amount,event_at,event_id)
                VALUES (@aggregate,@booking,@amount,@currency,@status,@paid,@refunded,@at,@id)
                ON CONFLICT (payment_id) DO UPDATE SET booking_id=excluded.booking_id,amount=excluded.amount,
                currency=excluded.currency,status=excluded.status,paid_at=excluded.paid_at,refunded_amount=excluded.refunded_amount,
                event_at=excluded.event_at,event_id=excluded.event_id
                WHERE (reporting_payments.event_at,reporting_payments.event_id)<(excluded.event_at,excluded.event_id)
                """,
            "ticket.issued" => """
                INSERT INTO reporting_tickets(ticket_id,booking_id,trip_id,issued_at)
                VALUES (@aggregate,@booking,@trip,@at)
                ON CONFLICT (ticket_id) DO UPDATE SET booking_id=excluded.booking_id,
                trip_id=excluded.trip_id,issued_at=LEAST(reporting_tickets.issued_at,excluded.issued_at)
                """,
            "ticket.checked_in" => """
                INSERT INTO reporting_tickets(ticket_id,trip_id,checkin_at,shift_id,employee_id,operator_id)
                VALUES (@aggregate,@trip,@at,@shift,@employee,@operator)
                ON CONFLICT (ticket_id) DO UPDATE SET checkin_at=excluded.checkin_at,shift_id=excluded.shift_id,
                employee_id=excluded.employee_id,operator_id=excluded.operator_id
                """,
            "shift.clocked_in" => """
                INSERT INTO reporting_shifts(shift_id,employee_id,operator_id,clock_in_at)
                VALUES (@aggregate,@employee,@operator,@at)
                ON CONFLICT (shift_id) DO UPDATE SET clock_in_at=excluded.clock_in_at
                """,
            "shift.clocked_out" => """
                INSERT INTO reporting_shifts(shift_id,employee_id,operator_id,clock_out_at)
                VALUES (@aggregate,@employee,@operator,@at)
                ON CONFLICT (shift_id) DO UPDATE SET clock_out_at=excluded.clock_out_at
                """,
            _ => throw new InvalidOperationException("Unsupported reporting event")
        };
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("aggregate", aggregate);
        command.Parameters.AddWithValue("at", at.UtcDateTime);
        command.Parameters.AddWithValue("id", id);
        switch (type)
        {
            case "bookings.upserted":
                command.Parameters.AddWithValue("trip", Number(fact, "trip_id"));
                AddOptional(command, "operator", OptionalNumber(fact, "operator_id"));
                AddOptional(command, "employee", OptionalNumber(fact, "employee_id"));
                command.Parameters.AddWithValue("amount", Money(fact, "amount"));
                command.Parameters.AddWithValue("status", String(fact, "status"));
                command.Parameters.AddWithValue("created", Date(fact, "created_at").UtcDateTime);
                break;
            case "payment.succeeded": case "payment.refunded":
                command.Parameters.AddWithValue("booking", Number(fact, "booking_id"));
                command.Parameters.AddWithValue("amount", Money(fact, "amount"));
                command.Parameters.AddWithValue("currency", String(fact, "currency"));
                command.Parameters.AddWithValue("status", String(fact, "status"));
                command.Parameters.AddWithValue("refunded", fact.TryGetProperty("refunded_amount", out _)
                    ? Money(fact, "refunded_amount") : String(fact, "status") == "REFUNDED" ? Money(fact, "amount") : 0m);
                command.Parameters.Add(new NpgsqlParameter("paid", NpgsqlDbType.TimestampTz)
                { Value = (object?)OptionalDate(fact, "paid_at")?.UtcDateTime ?? DBNull.Value });
                break;
            case "ticket.issued":
                command.Parameters.AddWithValue("booking", Number(fact, "booking_id"));
                command.Parameters.AddWithValue("trip", Number(fact, "trip_id"));
                break;
            case "ticket.checked_in":
                command.Parameters.AddWithValue("trip", Number(fact, "trip_id"));
                command.Parameters.AddWithValue("shift", Number(fact, "shift_id"));
                command.Parameters.AddWithValue("employee", Number(fact, "employee_id"));
                command.Parameters.AddWithValue("operator", Number(fact, "operator_id"));
                break;
            default:
                command.Parameters.AddWithValue("employee", Number(fact, "employee_id"));
                command.Parameters.AddWithValue("operator", Number(fact, "operator_id"));
                break;
        }
        await command.ExecuteNonQueryAsync();
    }

    private static long Number(JsonElement p, string key) => AsLong(p.GetProperty(key));
    private static long? OptionalNumber(JsonElement p, string key) => p.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? AsLong(value) : null;
    private static decimal Money(JsonElement p, string key)
    {
        var value = p.GetProperty(key);
        return value.ValueKind == JsonValueKind.String ? decimal.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetDecimal();
    }
    private static long AsLong(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? long.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetInt64();
    private static string String(JsonElement p, string key) => p.GetProperty(key).GetString()!;
    private static DateTimeOffset Date(JsonElement p, string key) => p.GetProperty(key).GetDateTimeOffset();
    private static DateTimeOffset? OptionalDate(JsonElement p, string key) => p.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetDateTimeOffset() : null;
    private static void AddOptional(NpgsqlCommand command, string name, long? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Bigint) { Value = (object?)value ?? DBNull.Value });
}
