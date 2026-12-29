using Bus.Api;
using Npgsql;

public static class TripCancellation
{
    public sealed record CancelInput(string Reason);

    public static void Map(WebApplication app) => app.MapPost("/admin/trips/{id:long}/cancel", Cancel);

    private static async Task<IResult> Cancel(long id, CancelInput input, HttpRequest request,
        NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (denied is not null) return denied;
        if (id < 1 || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 500)
            return Results.BadRequest();
        await using var connection = await db.OpenConnectionAsync(request.HttpContext.RequestAborted);
        await using var transaction = await connection.BeginTransactionAsync(request.HttpContext.RequestAborted);
        await using var update = new NpgsqlCommand("""
            UPDATE trips SET status='CANCELLED',version=version+1
            WHERE id=@id AND status IN ('SCHEDULED','BOARDING') AND departure_time>now()
            RETURNING *
            """, connection, transaction);
        update.Parameters.AddWithValue("id", id);
        var rows = await ApiHost.ReadRows(update);
        if (rows.Count == 0) return Results.Conflict(new { error = "Trip is missing, departed, or already cancelled" });
        await using (var holds = new NpgsqlCommand("UPDATE seat_holds SET status='RELEASED' WHERE trip_id=@trip AND status='ACTIVE'", connection, transaction))
        { holds.Parameters.AddWithValue("trip", id); await holds.ExecuteNonQueryAsync(); }
        await using (var seats = new NpgsqlCommand("UPDATE trip_seats SET status='AVAILABLE',hold_id=NULL,booking_id=NULL WHERE trip_id=@trip", connection, transaction))
        { seats.Parameters.AddWithValue("trip", id); await seats.ExecuteNonQueryAsync(); }
        await OutboxInfrastructure.EnqueueAsync(connection, transaction, "trip", "trips.upserted", id, rows[0]);
        await OutboxInfrastructure.EnqueueAsync(connection, transaction, "trip", "trip.cancelled", id,
            new { trip_id = id, reason = input.Reason.Trim(), admin_id = StaffAccess.AccountId(request) });
        await transaction.CommitAsync(request.HttpContext.RequestAborted);
        return Results.Accepted($"/admin/trips/{id}", new { trip_id = id, status = "CANCELLED",
            refunds = "QUEUED" });
    }
}
