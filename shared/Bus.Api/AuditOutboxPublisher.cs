using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Bus.Api;

public sealed class AuditOutboxPublisher(NpgsqlDataSource db, IHttpClientFactory clients,
    ILogger<AuditOutboxPublisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await PublishBatch(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Audit delivery failed"); }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task PublishBatch(CancellationToken token)
    {
        await using var claim = db.CreateCommand("""
            UPDATE outbox_events SET locked_until=now()+interval '30 seconds'
            WHERE id IN (SELECT id FROM outbox_events WHERE event_type='audit.activity'
              AND delivered_at IS NULL AND next_attempt_at<=now()
              AND (locked_until IS NULL OR locked_until<now())
              ORDER BY created_at LIMIT 30 FOR UPDATE SKIP LOCKED)
            RETURNING id,source,event_type,aggregate_id,created_at,payload::text,attempts,correlation_id
            """);
        var batch = new List<(OutboxEnvelope Event, int Attempts)>();
        await using (var reader = await claim.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
            {
                using var payload = JsonDocument.Parse(reader.GetString(5));
                batch.Add((new(reader.GetGuid(0),reader.GetString(1),reader.GetString(2),
                    reader.GetInt64(3),reader.GetDateTime(4),payload.RootElement.Clone(),
                    reader.IsDBNull(7) ? null : reader.GetGuid(7)),reader.GetInt32(6)));
            }
        foreach (var item in batch)
        {
            var success = false;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/events")
                    { Content = JsonContent.Create(item.Event) };
                request.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
                if (item.Event.CorrelationId is { } correlation)
                    request.Headers.Add("x-correlation-id", correlation.ToString("D"));
                using var response = await clients.CreateClient("audit").SendAsync(request, token);
                success = response.IsSuccessStatusCode;
                if (!success) logger.LogWarning("Audit rejected {EventId}: HTTP {Status}",item.Event.Id,(int)response.StatusCode);
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { logger.LogWarning(error,"Audit unavailable for {EventId}",item.Event.Id); }
            await using var update = db.CreateCommand(success
                ? "UPDATE outbox_events SET delivered_at=now(),locked_until=NULL WHERE id=@id"
                : "UPDATE outbox_events SET attempts=attempts+1,next_attempt_at=now()+@delay,locked_until=NULL WHERE id=@id");
            update.Parameters.AddWithValue("id",item.Event.Id);
            if (!success) update.Parameters.AddWithValue("delay",TimeSpan.FromSeconds(Math.Min(60,1 << Math.Min(item.Attempts+1,6))));
            await update.ExecuteNonQueryAsync(token);
        }
    }
}
