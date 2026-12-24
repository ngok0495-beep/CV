using Bus.Api;
using Npgsql;

public static class EmployeeAttendanceEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapPost("/shifts/{id:long}/clock-in", (long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db) =>
            Change(id, false, request, clients, db));
        app.MapPost("/shifts/{id:long}/clock-out", (long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db) =>
            Change(id, true, request, clients, db));
        app.MapGet("/employees/me/attendance", Attendance);
        app.MapGet("/internal/employees/{id:long}/scope", Scope);
    }

    private static async Task<IResult> Scope(long id, HttpRequest request, NpgsqlDataSource db)
    {
        if (!ApiHost.Authorized(request)) return Results.Unauthorized();
        await using var command = db.CreateCommand("""
            SELECT e.id,e.operator_id,e.auth_active,
                (SELECT a.shift_id FROM attendances a JOIN shifts s ON s.id=a.shift_id
                 WHERE a.employee_id=e.id AND a.operator_id=e.operator_id AND a.clock_out_at IS NULL
                   AND now() BETWEEN s.starts_at AND s.ends_at ORDER BY a.clock_in_at DESC LIMIT 1) AS active_shift_id
            FROM employees e WHERE e.id=@id
            """);
        command.Parameters.AddWithValue("id", id);
        var rows = await ApiHost.ReadRows(command);
        return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
    }

    private static async Task<IResult> Attendance(HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
        await using var command = db.CreateCommand("""
            SELECT a.shift_id,a.operator_id,a.clock_in_at,a.clock_out_at FROM attendances a
            JOIN employees e ON e.id=a.employee_id AND e.operator_id=a.operator_id
            WHERE a.employee_id=@id ORDER BY a.clock_in_at DESC LIMIT 100
            """);
        command.Parameters.AddWithValue("id", StaffAccess.AccountId(request));
        return Results.Ok(await ApiHost.ReadRows(command));
    }

    private static async Task<IResult> Change(long id, bool clockOut, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
        if (id < 1) return Results.BadRequest();
        var actor = StaffAccess.AccountId(request);
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var query = new NpgsqlCommand("""
            SELECT s.employee_id,s.operator_id,s.starts_at,s.ends_at,s.status,e.operator_id,e.auth_active
            FROM shifts s JOIN employees e ON e.id=s.employee_id WHERE s.id=@id FOR UPDATE OF s
            """, connection, transaction);
        query.Parameters.AddWithValue("id", id);
        long employeeId, operatorId; DateTime startsAt, endsAt; string status; long? currentOperator; bool active;
        await using (var reader = await query.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) return Results.NotFound();
            employeeId = reader.GetInt64(0); operatorId = reader.GetInt64(1);
            startsAt = reader.GetDateTime(2); endsAt = reader.GetDateTime(3); status = reader.GetString(4);
            currentOperator = reader.IsDBNull(5) ? null : reader.GetInt64(5); active = reader.GetBoolean(6);
        }
        if (employeeId != actor || currentOperator != operatorId) return Results.NotFound();
        if (!active) return Results.Forbid();
        await using var prior = new NpgsqlCommand("SELECT clock_in_at,clock_out_at FROM attendances WHERE shift_id=@id", connection, transaction);
        prior.Parameters.AddWithValue("id", id);
        DateTime? clockInAt = null, clockOutAt = null;
        await using (var reader = await prior.ExecuteReaderAsync())
            if (await reader.ReadAsync()) { clockInAt = reader.GetDateTime(0); clockOutAt = reader.IsDBNull(1) ? null : reader.GetDateTime(1); }
        if (!clockOut && clockInAt is not null) return Results.Ok(new { shift_id = id, clock_in_at = clockInAt, clock_out_at = clockOutAt });
        if (clockOut && clockOutAt is not null) return Results.Ok(new { shift_id = id, clock_in_at = clockInAt, clock_out_at = clockOutAt });
        var now = DateTime.UtcNow;
        if (!clockOut && (status != "PLANNED" || now < startsAt.AddMinutes(-15) || now > endsAt))
            return Results.Conflict(new { error = "Shift is not open for clock-in" });
        if (clockOut && (clockInAt is null || status != "ACTIVE" || now > endsAt.AddHours(24)))
            return Results.Conflict(new { error = "Shift is not active for clock-out" });
        if (clockOut)
        {
            await using var update = new NpgsqlCommand("UPDATE attendances SET clock_out_at=now() WHERE shift_id=@id", connection, transaction);
            update.Parameters.AddWithValue("id", id); await update.ExecuteNonQueryAsync();
        }
        else
        {
            await using var insert = new NpgsqlCommand("INSERT INTO attendances(shift_id,employee_id,operator_id,clock_in_at) VALUES (@shift,@employee,@operator,now())", connection, transaction);
            insert.Parameters.AddWithValue("shift", id); insert.Parameters.AddWithValue("employee", actor);
            insert.Parameters.AddWithValue("operator", operatorId); await insert.ExecuteNonQueryAsync();
        }
        await using var shift = new NpgsqlCommand("UPDATE shifts SET status=@status WHERE id=@id", connection, transaction);
        shift.Parameters.AddWithValue("id", id); shift.Parameters.AddWithValue("status", clockOut ? "COMPLETED" : "ACTIVE");
        await shift.ExecuteNonQueryAsync();
        await OutboxInfrastructure.EnqueueAsync(connection, transaction, "employee", clockOut ? "shift.clocked_out" : "shift.clocked_in", id,
            new { shift_id = id, employee_id = actor, operator_id = operatorId });
        await transaction.CommitAsync();
        return Results.Ok(new { shift_id = id, clock_in_at = clockInAt ?? now, clock_out_at = clockOut ? now : (DateTime?)null });
    }
}
