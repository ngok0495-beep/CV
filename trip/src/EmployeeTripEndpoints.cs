using Bus.Api;
using Npgsql;

public static class EmployeeTripEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/employee/trips", List);
        app.MapGet("/employee/trips/{id:long}", Details);
    }

    private static async Task<IResult> List(HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
        var (operatorId, _, scopeError) = await EmployeeOperatorScope.GetAsync(request, clients);
        if (scopeError is not null) return scopeError;
        await using var command = db.CreateCommand("""
            SELECT id,route_id,bus_id,departure_time,arrival_time,status,origin_city,destination_city,bus_plate,version
            FROM trips WHERE operator_id=@operator AND departure_time>=now()-interval '1 day'
            ORDER BY departure_time LIMIT 100
            """);
        command.Parameters.AddWithValue("operator", operatorId!.Value);
        return Results.Ok(await ApiHost.ReadRows(command));
    }

    private static async Task<IResult> Details(long id, HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var error = await StaffAccess.RequireAsync(request, clients, "EMPLOYEE"); if (error is not null) return error;
        var (operatorId, _, scopeError) = await EmployeeOperatorScope.GetAsync(request, clients);
        if (scopeError is not null) return scopeError;
        await using var command = db.CreateCommand("""
            SELECT id,route_id,bus_id,departure_time,arrival_time,status,origin_city,destination_city,bus_plate,version
            FROM trips WHERE id=@id AND operator_id=@operator
            """);
        command.Parameters.AddWithValue("id", id); command.Parameters.AddWithValue("operator", operatorId!.Value);
        var rows = await ApiHost.ReadRows(command);
        return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
    }
}
