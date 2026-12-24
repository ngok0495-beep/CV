using System.Net.Http.Json;
using System.Text.Json;
using Bus.Api;
using Npgsql;

public static class ReportingEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/admin/reports/revenue", Revenue);
        app.MapGet("/admin/reports/trips", Trips);
        app.MapGet("/admin/reports/reconciliation", Reconcile);
        app.MapPost("/admin/reports/rebuild", Rebuild);
        app.MapGet("/employee/reports/shifts/{id:long}", Shift);
        app.MapGet("/drivers/me/statistics", DriverStatistics);
    }

    private static async Task<IResult> Revenue(HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (denied is not null) return denied;
        if (!Window(request, out var from, out var to, out var operatorId)) return Results.BadRequest(new { error = "Invalid period or operator" });
        await using var command = db.CreateCommand("""
            SELECT p.currency,coalesce(sum(p.amount) FILTER (WHERE p.status IN ('SUCCEEDED','REFUNDED')),0) AS gross_amount,
                   coalesce(sum(p.amount) FILTER (WHERE p.status='REFUNDED'),0) AS refunded_amount,
                   coalesce(sum(p.amount) FILTER (WHERE p.status='SUCCEEDED'),0) AS net_amount,
                   count(*) FILTER (WHERE p.status='SUCCEEDED'),
                   count(*) FILTER (WHERE p.status='REFUNDED')
            FROM reporting_payments p JOIN reporting_bookings b ON b.booking_id=p.booking_id
            WHERE p.paid_at>=@from AND p.paid_at<@to AND (@operator IS NULL OR b.operator_id=@operator)
            GROUP BY p.currency ORDER BY p.currency
            """);
        command.Parameters.AddWithValue("from", from.UtcDateTime);
        command.Parameters.AddWithValue("to", to.UtcDateTime);
        command.Parameters.Add(new Npgsql.NpgsqlParameter("operator", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)operatorId ?? DBNull.Value });
        var rows = await ApiHost.ReadRows(command);
        await using var pending = db.CreateCommand("""
            SELECT count(*) FROM reporting_payments p LEFT JOIN reporting_bookings b ON b.booking_id=p.booking_id
            WHERE p.paid_at>=@from AND p.paid_at<@to AND b.booking_id IS NULL
            """);
        pending.Parameters.AddWithValue("from", from.UtcDateTime); pending.Parameters.AddWithValue("to", to.UtcDateTime);
        return Results.Ok(new { from, to, operator_id = operatorId, currencies = rows,
            unmatched_payment_count = (long)(await pending.ExecuteScalarAsync())!,
            note = "Amounts use the latest payment status; refunded payments have zero net revenue." });
    }

    private static async Task<IResult> Trips(HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db, ReportingTripCache cache)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (denied is not null) return denied;
        if (!Window(request, out var from, out var to, out var operatorId)) return Results.BadRequest();
        await using var versionQuery = db.CreateCommand("SELECT version FROM reporting_projection_version WHERE id=1");
        var version = (long)(await versionQuery.ExecuteScalarAsync())!;
        var key = $"trips:v1:{version}:{from.UtcTicks}:{to.UtcTicks}:{operatorId?.ToString() ?? "all"}";
        var cached = await cache.GetAsync(key, request.HttpContext.RequestAborted);
        if (cached is not null) return Results.Content(cached, "application/json");
        await using var command = db.CreateCommand("""
            SELECT b.trip_id,b.operator_id,count(DISTINCT b.booking_id) AS booking_count,
                count(DISTINCT b.booking_id) FILTER (WHERE b.status='CONFIRMED') AS confirmed_count,
                coalesce(sum(p.amount) FILTER (WHERE p.status='SUCCEEDED'),0) AS net_revenue_vnd,
                (SELECT count(*) FROM reporting_tickets t WHERE t.trip_id=b.trip_id AND t.issued_at IS NOT NULL) AS issued_tickets,
                (SELECT count(*) FROM reporting_tickets t WHERE t.trip_id=b.trip_id AND t.checkin_at IS NOT NULL) AS checked_in_tickets
            FROM reporting_bookings b LEFT JOIN reporting_payments p ON p.booking_id=b.booking_id AND p.currency='VND'
            WHERE b.created_at>=@from AND b.created_at<@to AND (@operator IS NULL OR b.operator_id=@operator)
            GROUP BY b.trip_id,b.operator_id ORDER BY b.trip_id LIMIT 500
            """);
        command.Parameters.AddWithValue("from", from.UtcDateTime); command.Parameters.AddWithValue("to", to.UtcDateTime);
        command.Parameters.Add(new Npgsql.NpgsqlParameter("operator", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)operatorId ?? DBNull.Value });
        var result = System.Text.Json.JsonSerializer.Serialize(new
            { from, to, operator_id = operatorId, trips = await ApiHost.ReadRows(command) });
        await cache.SetAsync(key, result, request.HttpContext.RequestAborted);
        return Results.Content(result, "application/json");
    }

    private static async Task<IResult> Shift(long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (denied is not null) return denied;
        await using var shift = db.CreateCommand("SELECT shift_id,employee_id,operator_id,clock_in_at,clock_out_at FROM reporting_shifts WHERE shift_id=@id AND employee_id=@employee");
        shift.Parameters.AddWithValue("id", id); shift.Parameters.AddWithValue("employee", StaffAccess.AccountId(request));
        var rows = await ApiHost.ReadRows(shift);
        if (rows.Count == 0) return Results.NotFound();
        var row = rows[0];
        var (currentOperator, _, scopeError) = await EmployeeOperatorScope.GetAsync(request, clients);
        if (scopeError is not null) return scopeError;
        if (currentOperator != long.Parse((string)row["operator_id"]!)) return Results.NotFound();
        if (row["clock_in_at"] is null) return Results.Conflict(new { error = "Shift has not started" });
        var from = (DateTime)row["clock_in_at"]!;
        var to = (DateTime?)row["clock_out_at"] ?? DateTime.UtcNow;
        await using var sales = db.CreateCommand("""
            SELECT count(DISTINCT b.booking_id),count(DISTINCT b.booking_id) FILTER (WHERE b.status='CONFIRMED'),
                   coalesce(sum(p.amount) FILTER (WHERE p.status='SUCCEEDED' AND p.currency='VND'),0)
            FROM reporting_bookings b LEFT JOIN reporting_payments p ON p.booking_id=b.booking_id
            WHERE b.employee_id=@employee AND b.operator_id=@operator AND b.created_at>=@from AND b.created_at<=@to
            """);
        sales.Parameters.AddWithValue("employee", StaffAccess.AccountId(request));
        sales.Parameters.AddWithValue("operator", long.Parse((string)row["operator_id"]!));
        sales.Parameters.AddWithValue("from", from); sales.Parameters.AddWithValue("to", to);
        await using var reader = await sales.ExecuteReaderAsync(); await reader.ReadAsync();
        var count = reader.GetInt64(0); var confirmed = reader.GetInt64(1); var net = reader.GetDecimal(2);
        await using var checkins = db.CreateCommand("SELECT count(*) FROM reporting_tickets WHERE shift_id=@id AND employee_id=@employee AND operator_id=@operator AND checkin_at IS NOT NULL");
        checkins.Parameters.AddWithValue("id", id); checkins.Parameters.AddWithValue("employee", StaffAccess.AccountId(request));
        checkins.Parameters.AddWithValue("operator", long.Parse((string)row["operator_id"]!));
        return Results.Ok(new { shift_id = id, employee_id = row["employee_id"], operator_id = row["operator_id"],
            clock_in_at = row["clock_in_at"], clock_out_at = row["clock_out_at"],
            sales_count = count, confirmed_sales_count = confirmed, confirmed_amount_vnd = net,
            checkin_count = (long)(await checkins.ExecuteScalarAsync())! });
    }

    private static async Task<IResult> DriverStatistics(HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "DRIVER"); if (denied is not null) return denied;
        if (!Window(request, out var from, out var to, out var operatorId) || operatorId is not null) return Results.BadRequest();
        try
        {
            using var scopeRequest = new HttpRequestMessage(HttpMethod.Get,
                $"/internal/drivers/{StaffAccess.AccountId(request)}/scope");
            scopeRequest.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
            using var scopeResponse = await clients.CreateClient("driver-scope").SendAsync(scopeRequest);
            if (!scopeResponse.IsSuccessStatusCode) return Results.StatusCode(503);
            using var scope = await scopeResponse.Content.ReadFromJsonAsync<JsonDocument>();
            var scopeRoot = scope!.RootElement;
            if (!scopeRoot.GetProperty("auth_active").GetBoolean()) return Results.Forbid();
            if (!scopeRoot.TryGetProperty("operator_id", out var currentOperatorElement) ||
                currentOperatorElement.ValueKind == JsonValueKind.Null) return Results.Forbid();
            var currentOperator = long.Parse(currentOperatorElement.ToString());
            using var sourceRequest = new HttpRequestMessage(HttpMethod.Get,
                $"/internal/reporting/driver-trips/{StaffAccess.AccountId(request)}");
            sourceRequest.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
            using var sourceResponse = await clients.CreateClient("dispatch").SendAsync(sourceRequest);
            sourceResponse.EnsureSuccessStatusCode();
            using var source = await sourceResponse.Content.ReadFromJsonAsync<JsonDocument>();
            var trips = source!.RootElement.EnumerateArray()
                .Where(x => long.Parse(x.GetProperty("operator_id").ToString()) == currentOperator &&
                    x.GetProperty("starts_at").GetDateTimeOffset() >= from &&
                    x.GetProperty("starts_at").GetDateTimeOffset() < to)
                .Select(x => new { Id = long.Parse(x.GetProperty("trip_id").GetString()!),
                    Status = x.GetProperty("status").GetString()! }).ToArray();
            var ids = trips.Select(x => x.Id).Distinct().ToArray();
            await using var command = db.CreateCommand("""
                SELECT count(*) FILTER (WHERE issued_at IS NOT NULL),
                       count(*) FILTER (WHERE checkin_at IS NOT NULL)
                FROM reporting_tickets WHERE trip_id=ANY(@ids)
                """);
            command.Parameters.AddWithValue("ids", ids);
            await using var reader = await command.ExecuteReaderAsync(); await reader.ReadAsync();
            return Results.Ok(new { driver_id = StaffAccess.AccountId(request), from, to,
                assigned_trips = trips.Length, completed_trips = trips.Count(x => x.Status == "COMPLETED"),
                issued_tickets = reader.GetInt64(0), checked_in_tickets = reader.GetInt64(1) });
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        { return Results.StatusCode(503); }
    }

    private static async Task<IResult> Reconcile(HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (denied is not null) return denied;
        if (!Window(request, out var from, out var to, out var operatorId) || operatorId is not null) return Results.BadRequest();
        var currency = request.Query["currency"].FirstOrDefault() ?? "VND";
        if (currency.Length is < 3 or > 3) return Results.BadRequest();
        await using var command = db.CreateCommand("""
            SELECT coalesce(sum(amount) FILTER (WHERE status IN ('SUCCEEDED','REFUNDED')),0),
                   coalesce(sum(amount) FILTER (WHERE status='REFUNDED'),0),
                   coalesce(sum(amount) FILTER (WHERE status='SUCCEEDED'),0),count(*)
            FROM reporting_payments WHERE paid_at>=@from AND paid_at<@to AND currency=@currency
            """);
        command.Parameters.AddWithValue("from", from.UtcDateTime); command.Parameters.AddWithValue("to", to.UtcDateTime);
        command.Parameters.AddWithValue("currency", currency);
        await using var reader = await command.ExecuteReaderAsync(); await reader.ReadAsync();
        var gross = reader.GetDecimal(0); var refunds = reader.GetDecimal(1);
        var net = reader.GetDecimal(2); var count = reader.GetInt64(3);
        try
        {
            using var sourceRequest = new HttpRequestMessage(HttpMethod.Get,
                $"/internal/reporting/reconciliation?from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}&currency={currency}");
            sourceRequest.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
            using var sourceResponse = await clients.CreateClient("payment").SendAsync(sourceRequest);
            sourceResponse.EnsureSuccessStatusCode();
            using var source = await sourceResponse.Content.ReadFromJsonAsync<JsonDocument>();
            var expected = source!.RootElement.GetProperty("net_amount").GetDecimal();
            return Results.Ok(new { from, to, currency, projection = new { gross_amount = gross, refunded_amount = refunds,
                net_amount = net, payment_count = count }, payment_net_amount = expected,
                difference = net - expected, matches = net == expected });
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        { return Results.StatusCode(503); }
    }

    private static async Task<IResult> Rebuild(HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "ADMIN"); if (denied is not null) return denied;
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var block = new NpgsqlCommand("LOCK TABLE reporting_events IN SHARE ROW EXCLUSIVE MODE; TRUNCATE reporting_bookings,reporting_payments,reporting_tickets,reporting_shifts", connection, transaction))
            await block.ExecuteNonQueryAsync();
        await using var command = new NpgsqlCommand("SELECT id,event_type,aggregate_id,occurred_at,fact::text FROM reporting_events ORDER BY occurred_at,id", connection, transaction);
        var events = new List<(Guid Id, string Type, long Aggregate, DateTimeOffset At, JsonElement Fact)>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
            {
                using var fact = JsonDocument.Parse(reader.GetString(4));
                events.Add((reader.GetGuid(0), reader.GetString(1), reader.GetInt64(2), reader.GetDateTime(3), fact.RootElement.Clone()));
            }
        foreach (var item in events)
            await ReportingInbox.ProjectAsync(connection, transaction, item.Id, item.Type, item.Aggregate, item.At, item.Fact);
        await using (var bump = new NpgsqlCommand("UPDATE reporting_projection_version SET version=version+1 WHERE id=1",connection,transaction))
            await bump.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        return Results.Ok(new { replayed_events = events.Count });
    }

    private static bool Window(HttpRequest request, out DateTimeOffset from, out DateTimeOffset to, out long? operatorId)
    {
        from = default; to = default;
        operatorId = null;
        var rawOperator = request.Query["operator_id"].FirstOrDefault();
        if (rawOperator is not null)
        {
            if (!long.TryParse(rawOperator, out var parsed) || parsed < 1) { from = to = default; return false; }
            operatorId = parsed;
        }
        return DateTimeOffset.TryParse(request.Query["from"], out from)
            && DateTimeOffset.TryParse(request.Query["to"], out to)
            && from < to && to - from <= TimeSpan.FromDays(366);
    }
}
