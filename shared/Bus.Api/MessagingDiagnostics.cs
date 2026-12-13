using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace Bus.Api;

public static class MessagingDiagnostics
{
    private static long failedConsumerAttempts;
    private static long processedConsumerEvents;
    private static long duplicateConsumerEvents;

    public static void FailedAttempt() => Interlocked.Increment(ref failedConsumerAttempts);
    public static void Processed(bool duplicate)
    {
        if (duplicate) Interlocked.Increment(ref duplicateConsumerEvents);
        else Interlocked.Increment(ref processedConsumerEvents);
    }

    public static async Task<IResult> SnapshotAsync(HttpRequest request, NpgsqlDataSource db,
        OutboxSettings settings, IHttpClientFactory clients)
    {
        if (!ApiHost.Authorized(request)) return Results.Unauthorized();
        await using var command = db.CreateCommand("""
            WITH pending AS (
              SELECT created_at, attempts,
                delivered_at IS NULL AND event_type <> 'audit.activity'
                  AND (event_type <> ALL(@broker_types) OR event_type = ANY(@dual_types)) AS http_pending,
                broker_delivered_at IS NULL AND event_type = ANY(@broker_types)
                  AND (event_type = ANY(@dual_types) OR delivered_at IS NULL) AS broker_pending
              FROM outbox_events
            )
            SELECT
              count(*) FILTER (WHERE http_pending),
              count(*) FILTER (WHERE broker_pending),
              count(*) FILTER (WHERE attempts > 0 AND (http_pending OR broker_pending)),
              coalesce(max(attempts) FILTER (WHERE http_pending OR broker_pending), 0),
              extract(epoch from now() - min(created_at) FILTER (WHERE http_pending OR broker_pending))
            FROM pending
            """);
        command.Parameters.AddWithValue("broker_types", settings.BrokerTypes);
        command.Parameters.AddWithValue("dual_types", settings.DualTypes);
        await using var reader = await command.ExecuteReaderAsync(request.HttpContext.RequestAborted);
        await reader.ReadAsync(request.HttpContext.RequestAborted);
        var pendingHttp = reader.GetInt64(0);
        var pendingBroker = reader.GetInt64(1);
        var retriedPending = reader.GetInt64(2);
        var maxAttempts = reader.GetInt32(3);
        var oldestSeconds = reader.IsDBNull(4) ? (decimal?)null : reader.GetDecimal(4);
        var deadLetterMessages = await ErrorQueueDepthAsync(settings.Source, clients, request.HttpContext.RequestAborted);
        return Results.Ok(new
        {
            source = settings.Source,
            outbox_pending_http = pendingHttp,
            outbox_pending_broker = pendingBroker,
            outbox_retried_pending = retriedPending,
            outbox_max_attempts = maxAttempts,
            outbox_oldest_pending_seconds = oldestSeconds,
            consumer_failed_attempts = Interlocked.Read(ref failedConsumerAttempts),
            consumer_processed_events = Interlocked.Read(ref processedConsumerEvents),
            consumer_duplicate_events = Interlocked.Read(ref duplicateConsumerEvents),
            dead_letter_messages = deadLetterMessages
        });
    }

    private static async Task<long?> ErrorQueueDepthAsync(string source, IHttpClientFactory clients, CancellationToken token)
    {
        var host = Environment.GetEnvironmentVariable("RABBITMQ_HOST");
        var user = Environment.GetEnvironmentVariable("RABBITMQ_USER");
        var password = Environment.GetEnvironmentVariable("RABBITMQ_PASSWORD");
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(password)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"http://{host}:15672/api/queues/%2F/{Uri.EscapeDataString(source + "-integration-v1_error")}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var response = await clients.CreateClient().SendAsync(request, timeout.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return 0;
            if (!response.IsSuccessStatusCode) return null;
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token), cancellationToken: timeout.Token);
            return body.RootElement.GetProperty("messages").GetInt64();
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            return null;
        }
    }
}
