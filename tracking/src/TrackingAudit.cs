using Bus.Api;
using Npgsql;

public static class TrackingAudit
{
    public static string Role(HttpRequest request) => new[] { "ADMIN", "DRIVER", "EMPLOYEE", "USER" }
        .FirstOrDefault(request.HttpContext.User.IsInRole) ?? "UNKNOWN";

    public static async Task LogAsync(NpgsqlDataSource db, HttpRequest request, long tripId, string action)
    {
        await using var command = db.CreateCommand("INSERT INTO tracking_actions(trip_id,actor_id,actor_role,action) VALUES (@trip,@actor,@role,@action)");
        command.Parameters.AddWithValue("trip", tripId); command.Parameters.AddWithValue("actor", StaffAccess.AccountId(request));
        command.Parameters.AddWithValue("role", Role(request)); command.Parameters.AddWithValue("action", action);
        await command.ExecuteNonQueryAsync();
    }
}
