using System.Text.Json;
using Bus.Api;
using Npgsql;
using NpgsqlTypes;

public sealed class AuditInbox : IOutboxBusinessHandler
{
    private static readonly HashSet<string> Sources = ["auth","user","catalog","trip","fleet","driver",
        "employee","dispatch","booking","payment","notification","ticket","tracking","reporting"];
    private static readonly HashSet<string> WorkerSources = ["booking", "ticket", "notification", "tracking", "reporting"];

    public async Task ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, OutboxEnvelope message)
    {
        if (message.Type != "audit.activity" || !Sources.Contains(message.Source)) return;
        var p = message.Payload;
        var actor = p.GetProperty("actor_id").GetInt64();
        var role = p.GetProperty("actor_role").GetString();
        var action = p.GetProperty("action").GetString();
        var resource = p.GetProperty("resource").GetString();
        if (resource is { Length: > 0 } && !resource.StartsWith('/')) resource = "/" + resource;
        var status = p.GetProperty("status_code").GetInt32();
        var correlation = p.GetProperty("correlation_id").GetGuid();
        var target = p.TryGetProperty("target_id", out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetInt64() : (long?)null;
        var userActor = actor > 0 && actor == message.AggregateId && role is ("ADMIN" or "USER" or "DRIVER" or "EMPLOYEE")
            && action is ("GET" or "POST" or "PUT" or "PATCH" or "DELETE");
        var anonymousActor = actor == 0 && message.AggregateId == 0 && message.Source == "auth"
            && role == "ANONYMOUS" && action == "POST" && resource == "/auth/login" && status == 401 && target is null;
        var workerActor = actor == 0 && message.AggregateId == 0 && WorkerSources.Contains(message.Source) && role == "SYSTEM"
            && action == "CONSUME" && resource is not null && resource.StartsWith("/broker/", StringComparison.Ordinal)
            && status == 200 && target > 0;
        if (!(userActor || anonymousActor || workerActor) ||
            string.IsNullOrEmpty(resource) || !resource.StartsWith('/') || resource.Length > 200 ||
            resource.Contains('?') || status is < 200 or > 599 || correlation == Guid.Empty)
            throw new InvalidOperationException("Invalid audit event");
        await using var insert = new NpgsqlCommand("""
            INSERT INTO audit_events(id,source,actor_id,actor_role,action,resource,target_id,status_code,correlation_id,occurred_at)
            VALUES (@id,@source,@actor,@role,@action,@resource,@target,@status,@correlation,@at)
            ON CONFLICT (id) DO NOTHING RETURNING id
            """,connection,transaction);
        insert.Parameters.AddWithValue("id",message.Id);
        insert.Parameters.AddWithValue("source",message.Source);
        insert.Parameters.AddWithValue("actor",actor);
        insert.Parameters.AddWithValue("role",role!);
        insert.Parameters.AddWithValue("action",action!);
        insert.Parameters.AddWithValue("resource",resource);
        insert.Parameters.Add(new NpgsqlParameter("target",NpgsqlDbType.Bigint) { Value = (object?)target ?? DBNull.Value });
        insert.Parameters.AddWithValue("status",status);
        insert.Parameters.AddWithValue("correlation",correlation);
        insert.Parameters.AddWithValue("at",message.OccurredAt.UtcDateTime);
        if (await insert.ExecuteScalarAsync() is null || status < 400) return;
        await using var security = new NpgsqlCommand("INSERT INTO security_events(id,status_code,occurred_at) VALUES (@id,@status,@at) ON CONFLICT DO NOTHING",connection,transaction);
        security.Parameters.AddWithValue("id",message.Id);
        security.Parameters.AddWithValue("status",status);
        security.Parameters.AddWithValue("at",message.OccurredAt.UtcDateTime);
        await security.ExecuteNonQueryAsync();
    }
}
