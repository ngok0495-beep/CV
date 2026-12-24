using System.Net.Http.Json;
using Bus.Api;
using Npgsql;

public static class EmployeeShiftReports
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/employee/reports/shift/{id:long}", Report);
    }

    private static async Task<IResult> Report(long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
        await using var command = db.CreateCommand("""
            SELECT s.employee_id,s.operator_id,s.starts_at,s.ends_at,e.operator_id,e.auth_active,
                   a.clock_in_at,a.clock_out_at
            FROM shifts s JOIN employees e ON e.id=s.employee_id
            LEFT JOIN attendances a ON a.shift_id=s.id
            WHERE s.id=@id
            """);
        command.Parameters.AddWithValue("id", id);
        long employeeId, operatorId; DateTime startsAt, endsAt; long? currentOperator; bool active;
        DateTime? clockIn, clockOut;
        await using (var reader = await command.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) return Results.NotFound();
            employeeId = reader.GetInt64(0); operatorId = reader.GetInt64(1);
            startsAt = reader.GetDateTime(2); endsAt = reader.GetDateTime(3);
            currentOperator = reader.IsDBNull(4) ? null : reader.GetInt64(4); active = reader.GetBoolean(5);
            clockIn = reader.IsDBNull(6) ? null : reader.GetDateTime(6);
            clockOut = reader.IsDBNull(7) ? null : reader.GetDateTime(7);
        }
        if (employeeId != StaffAccess.AccountId(request) || currentOperator != operatorId) return Results.NotFound();
        if (!active) return Results.Forbid();
        var window = new EmployeeShiftWindow(id, employeeId, operatorId,
            new DateTimeOffset(startsAt, TimeSpan.Zero), new DateTimeOffset(endsAt, TimeSpan.Zero));
        try
        {
            using var salesRequest = new HttpRequestMessage(HttpMethod.Post, "/internal/employee/sales-summary")
            { Content = JsonContent.Create(window) };
            salesRequest.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
            using var checkinsRequest = new HttpRequestMessage(HttpMethod.Post, "/internal/employee/checkin-summary")
            { Content = JsonContent.Create(window) };
            checkinsRequest.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
            using var sales = await clients.CreateClient("booking-report").SendAsync(salesRequest);
            using var checkins = await clients.CreateClient("ticket-report").SendAsync(checkinsRequest);
            if (!sales.IsSuccessStatusCode || !checkins.IsSuccessStatusCode) return Results.StatusCode(503);
            var saleData = await sales.Content.ReadFromJsonAsync<SalesSummary>();
            var checkinData = await checkins.Content.ReadFromJsonAsync<CheckinSummary>();
            if (saleData is null || checkinData is null) return Results.StatusCode(503);
            return Results.Ok(new { shift_id = id, employee_id = employeeId, operator_id = operatorId,
                clock_in_at = clockIn, clock_out_at = clockOut,
                sales_count = saleData.SalesCount, confirmed_sales_count = saleData.ConfirmedCount,
                confirmed_amount_vnd = saleData.ConfirmedAmountVnd, checkin_count = checkinData.CheckinCount });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        { return Results.StatusCode(503); }
    }

    private sealed record SalesSummary(
        [property: System.Text.Json.Serialization.JsonPropertyName("sales_count")] long SalesCount,
        [property: System.Text.Json.Serialization.JsonPropertyName("confirmed_count")] long ConfirmedCount,
        [property: System.Text.Json.Serialization.JsonPropertyName("confirmed_amount_vnd")] decimal ConfirmedAmountVnd);
    private sealed record CheckinSummary(
        [property: System.Text.Json.Serialization.JsonPropertyName("checkin_count")] long CheckinCount);
}
