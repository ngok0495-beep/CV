using System.Net.Http.Json;
using Bus.Api;
using Npgsql;

public sealed class ReportingReplayWorker(NpgsqlDataSource db, IHttpClientFactory clients,
    ReportingInbox inbox, ILogger<ReportingReplayWorker> logger) : BackgroundService
{
    private static readonly string[] Sources = ["booking", "payment", "ticket", "employee"];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            foreach (var source in Sources)
            {
                try { await ReplaySourceAsync(source, stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception error) { logger.LogWarning(error, "Reporting replay unavailable from {Source}", source); }
            }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }

    private async Task ReplaySourceAsync(string source, CancellationToken token)
    {
        for (var page = 0; page < 50; page++)
        {
            await using var cursor = db.CreateCommand("SELECT occurred_at,event_id FROM reporting_cursors WHERE source=@source");
            cursor.Parameters.AddWithValue("source", source);
            DateTimeOffset? after = null; Guid? id = null;
            await using (var reader = await cursor.ExecuteReaderAsync(token))
                if (await reader.ReadAsync(token)) { after = reader.GetDateTime(0); id = reader.GetGuid(1); }
            var path = "/internal/reporting/events" + (after is null ? "" :
                $"?after={Uri.EscapeDataString(after.Value.ToString("O"))}&id={id}");
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
            using var response = await clients.CreateClient(source).SendAsync(request, token);
            response.EnsureSuccessStatusCode();
            var events = await response.Content.ReadFromJsonAsync<List<OutboxEnvelope>>(cancellationToken: token) ?? [];
            foreach (var item in events)
            {
                await using var connection = await db.OpenConnectionAsync(token);
                await using var transaction = await connection.BeginTransactionAsync(token);
                await using var insert = new NpgsqlCommand("INSERT INTO inbox_events(id,source,event_type) VALUES (@id,@source,@type) ON CONFLICT DO NOTHING RETURNING id", connection, transaction);
                insert.Parameters.AddWithValue("id", item.Id);
                insert.Parameters.AddWithValue("source", item.Source);
                insert.Parameters.AddWithValue("type", item.Type);
                if (await insert.ExecuteScalarAsync(token) is not null)
                    await inbox.ApplyAsync(connection, transaction, item);
                await using var advance = new NpgsqlCommand("""
                    INSERT INTO reporting_cursors(source,occurred_at,event_id) VALUES (@source,@at,@id)
                    ON CONFLICT (source) DO UPDATE SET occurred_at=excluded.occurred_at,event_id=excluded.event_id,updated_at=now()
                    WHERE (reporting_cursors.occurred_at,reporting_cursors.event_id)<(excluded.occurred_at,excluded.event_id)
                    """, connection, transaction);
                advance.Parameters.AddWithValue("source", source);
                advance.Parameters.AddWithValue("at", item.OccurredAt.UtcDateTime);
                advance.Parameters.AddWithValue("id", item.Id);
                await advance.ExecuteNonQueryAsync(token);
                await transaction.CommitAsync(token);
            }
            if (events.Count < 100) break;
        }
    }
}
