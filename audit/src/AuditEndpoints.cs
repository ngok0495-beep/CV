using Bus.Api;
using Npgsql;
using NpgsqlTypes;

public static class AuditEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/admin/audit/events", Events);
    }

    private static async Task<IResult> Events(HttpRequest request, IHttpClientFactory clients, NpgsqlDataSource db)
    {
        var denied = await StaffAccess.RequireAsync(request, clients, "ADMIN");
        if (denied is not null) return denied;
        var now = DateTimeOffset.UtcNow;
        var fromText = request.Query["from"].FirstOrDefault();
        var toText = request.Query["to"].FirstOrDefault();
        var from = fromText is null ? now.AddDays(-1) : DateTimeOffset.TryParse(fromText, out var parsedFrom) ? parsedFrom : default;
        var to = toText is null ? now : DateTimeOffset.TryParse(toText, out var parsedTo) ? parsedTo : default;
        if (from == default || to == default || from >= to || to - from > TimeSpan.FromDays(90))
            return Results.BadRequest(new { error = "Invalid period" });
        if (!int.TryParse(request.Query["limit"].FirstOrDefault() ?? "50", out var limit) || limit is < 1 or > 100)
            return Results.BadRequest(new { error = "Invalid limit" });
        if (!OptionalLong(request.Query["actor_id"].FirstOrDefault(), out var actor, allowZero: true) ||
            !OptionalLong(request.Query["target_id"].FirstOrDefault(), out var target))
            return Results.BadRequest(new { error = "Invalid ID" });
        var role = request.Query["role"].FirstOrDefault();
        if (role is not null && role is not ("ADMIN" or "USER" or "DRIVER" or "EMPLOYEE" or "ANONYMOUS" or "SYSTEM")) return Results.BadRequest();
        var source = request.Query["source"].FirstOrDefault();
        if (source is { Length: > 30 } || source is not null && !source.All(c => char.IsAsciiLetterLower(c))) return Results.BadRequest();
        var correlationText = request.Query["correlation_id"].FirstOrDefault();
        Guid? correlation = null;
        if (correlationText is not null)
        {
            if (!Guid.TryParse(correlationText, out var parsed)) return Results.BadRequest();
            correlation = parsed;
        }
        var beforeText = request.Query["before"].FirstOrDefault();
        var beforeIdText = request.Query["before_id"].FirstOrDefault();
        DateTimeOffset? before = null; Guid? beforeId = null;
        if (beforeText is not null || beforeIdText is not null)
        {
            if (!DateTimeOffset.TryParse(beforeText, out var parsedBefore) || !Guid.TryParse(beforeIdText, out var parsedId))
                return Results.BadRequest(new { error = "Invalid cursor" });
            before = parsedBefore; beforeId = parsedId;
        }
        await using var command = db.CreateCommand("""
            SELECT id,source,actor_id,actor_role,action,resource,target_id,status_code,correlation_id,occurred_at
            FROM audit_events
            WHERE occurred_at>=@from AND occurred_at<@to
              AND (@actor IS NULL OR actor_id=@actor)
              AND (@target IS NULL OR target_id=@target)
              AND (@role IS NULL OR actor_role=@role)
              AND (@source IS NULL OR source=@source)
              AND (@correlation IS NULL OR correlation_id=@correlation)
              AND (@before IS NULL OR (occurred_at,id)<(@before,@before_id))
            ORDER BY occurred_at DESC,id DESC LIMIT @limit
            """);
        command.Parameters.AddWithValue("from",from.UtcDateTime);
        command.Parameters.AddWithValue("to",to.UtcDateTime);
        command.Parameters.AddWithValue("limit",limit);
        command.Parameters.Add(new NpgsqlParameter("actor",NpgsqlDbType.Bigint) { Value = (object?)actor ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("target",NpgsqlDbType.Bigint) { Value = (object?)target ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("role",NpgsqlDbType.Text) { Value = (object?)role ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("source",NpgsqlDbType.Text) { Value = (object?)source ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("correlation",NpgsqlDbType.Uuid) { Value = (object?)correlation ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("before",NpgsqlDbType.TimestampTz) { Value = (object?)before?.UtcDateTime ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("before_id",NpgsqlDbType.Uuid) { Value = (object?)beforeId ?? DBNull.Value });
        var rows = await ApiHost.ReadRows(command);
        return Results.Ok(new { items = rows, next_cursor = rows.Count == limit ? new
        { before = rows[^1]["occurred_at"], before_id = rows[^1]["id"] } : null });
    }

    private static bool OptionalLong(string? value, out long? result, bool allowZero = false)
    {
        result = null;
        if (value is null) return true;
        if (!long.TryParse(value, out var number) || number < (allowZero ? 0 : 1)) return false;
        result = number;
        return true;
    }
}
