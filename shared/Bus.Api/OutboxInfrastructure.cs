using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Bus.Api;

public sealed record OutboxEnvelope(Guid Id, string Source, string Type, long AggregateId, DateTimeOffset OccurredAt, JsonElement Payload,
    Guid? CorrelationId = null);
public sealed record OutboxSettings(string Source, string[] Targets, string[] BrokerTypes, string[] DualTypes);
public interface IOutboxBusinessHandler
{
    Task ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, OutboxEnvelope message);
}

public static class OutboxInfrastructure
{
    public static void AddServices(IServiceCollection services, string source, string connectionString)
    {
        services.AddSingleton(NpgsqlDataSource.Create(connectionString));
        var brokerTypes = (Environment.GetEnvironmentVariable("OUTBOX_BROKER_TYPES") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var dualTypes = (Environment.GetEnvironmentVariable("OUTBOX_DUAL_TYPES") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        services.AddSingleton(new OutboxSettings(source, (Environment.GetEnvironmentVariable("OUTBOX_TARGETS") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), brokerTypes, dualTypes));
        services.AddHttpClient("outbox", client => client.Timeout = TimeSpan.FromSeconds(5));
        services.AddHostedService<OutboxPublisher>();
        if (Environment.GetEnvironmentVariable("AUDIT_SERVICE_URL") is { Length: > 0 } auditUrl)
        {
            services.AddHttpClient("audit", client => { client.BaseAddress = new Uri(auditUrl); client.Timeout = TimeSpan.FromSeconds(5); });
            services.AddHostedService<AuditOutboxPublisher>();
        }
        if (brokerTypes.Length > 0) services.AddHostedService<BrokerOutboxPublisher>();
    }

    public static async Task InitializeAsync(WebApplication app)
    {
        var db = app.Services.GetRequiredService<NpgsqlDataSource>();
        await using var command = db.CreateCommand("""
            CREATE TABLE IF NOT EXISTS outbox_events (
                id UUID PRIMARY KEY, source TEXT NOT NULL, event_type TEXT NOT NULL,
                aggregate_id BIGINT NOT NULL, payload JSONB NOT NULL,
                created_at TIMESTAMPTZ NOT NULL DEFAULT now(), delivered_at TIMESTAMPTZ,
                attempts INTEGER NOT NULL DEFAULT 0, next_attempt_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                locked_until TIMESTAMPTZ
            );
            ALTER TABLE outbox_events ADD COLUMN IF NOT EXISTS broker_delivered_at TIMESTAMPTZ;
            ALTER TABLE outbox_events ADD COLUMN IF NOT EXISTS correlation_id UUID;
            CREATE TABLE IF NOT EXISTS outbox_dual_cutovers(event_type TEXT PRIMARY KEY, cutover_at TIMESTAMPTZ NOT NULL DEFAULT now());
            CREATE INDEX IF NOT EXISTS outbox_pending_idx ON outbox_events (next_attempt_at, created_at) WHERE delivered_at IS NULL;
            CREATE INDEX IF NOT EXISTS outbox_aggregate_idx ON outbox_events (source, event_type, aggregate_id);
            CREATE TABLE IF NOT EXISTS inbox_events (
                id UUID PRIMARY KEY, source TEXT NOT NULL, event_type TEXT NOT NULL,
                received_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            CREATE TABLE IF NOT EXISTS service_refs (
                source TEXT NOT NULL, resource TEXT NOT NULL, id BIGINT NOT NULL,
                payload JSONB NOT NULL, event_at TIMESTAMPTZ NOT NULL DEFAULT to_timestamp(0),
                updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                PRIMARY KEY (source, resource, id)
            );
            ALTER TABLE service_refs ADD COLUMN IF NOT EXISTS event_at TIMESTAMPTZ NOT NULL DEFAULT to_timestamp(0);
            """);
        await command.ExecuteNonQueryAsync();
        foreach (var dualType in app.Services.GetRequiredService<OutboxSettings>().DualTypes)
        {
            await using var connection = await db.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using var cutover = new NpgsqlCommand("INSERT INTO outbox_dual_cutovers(event_type) VALUES (@type) ON CONFLICT DO NOTHING RETURNING event_type", connection, transaction);
            cutover.Parameters.AddWithValue("type", dualType);
            if (await cutover.ExecuteScalarAsync() is not null)
            {
                await using var old = new NpgsqlCommand("UPDATE outbox_events SET broker_delivered_at=delivered_at WHERE event_type=@type AND delivered_at IS NOT NULL AND broker_delivered_at IS NULL", connection, transaction);
                old.Parameters.AddWithValue("type", dualType);
                await old.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
        }
        var source = app.Services.GetRequiredService<OutboxSettings>().Source;
        var tables = source switch
        {
            "user" => new[] { "user_profiles" },
            "catalog" => new[] { "routes", "buses" },
            "trip" => new[] { "trips" },
            "booking" => new[] { "bookings" },
            "payment" => new[] { "payments" },
            _ => []
        };
        foreach (var table in tables)
        {
            var payload = source == "user" ? "jsonb_build_object('id', t.id)" : "to_jsonb(t)";
            await using var backfill = db.CreateCommand($"""
                INSERT INTO outbox_events (id, source, event_type, aggregate_id, payload)
                SELECT gen_random_uuid(), @source, @type, t.id, {payload} FROM {table} t
                WHERE NOT EXISTS (
                    SELECT 1 FROM outbox_events o
                    WHERE o.source = @source AND o.event_type = @type AND o.aggregate_id = t.id
                )
                """);
            backfill.Parameters.AddWithValue("source", source);
            backfill.Parameters.AddWithValue("type", $"{table}.upserted");
            await backfill.ExecuteNonQueryAsync();
        }
    }

    public static async Task EnqueueAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string source, string type, long aggregateId, object payload)
    {
        await using var command = new NpgsqlCommand("INSERT INTO outbox_events (id, source, event_type, aggregate_id, payload, correlation_id) VALUES (@id, @source, @type, @aggregate_id, @payload, @correlation)", connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("source", source);
        command.Parameters.AddWithValue("type", type);
        command.Parameters.AddWithValue("aggregate_id", aggregateId);
        command.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(payload) });
        command.Parameters.Add(new NpgsqlParameter("correlation", NpgsqlDbType.Uuid) { Value = (object?)CorrelationContext.Current ?? DBNull.Value });
        await command.ExecuteNonQueryAsync();
    }

    public static void MapInbox(WebApplication app)
    {
        var destination = app.Services.GetRequiredService<OutboxSettings>().Source;
        app.MapGet("/internal/reporting/events", async Task<IResult> (HttpRequest request, NpgsqlDataSource db) =>
        {
            if (!ApiHost.Authorized(request)) return Results.Unauthorized();
            var allowed = destination switch
            {
                "payment" => new[] { "payment.succeeded", "payment.refunded" },
                "booking" => new[] { "bookings.upserted" },
                "ticket" => new[] { "ticket.issued", "ticket.checked_in" },
                "employee" => new[] { "shift.clocked_in", "shift.clocked_out" },
                _ => Array.Empty<string>()
            };
            if (allowed.Length == 0) return Results.NotFound();
            var afterText = request.Query["after"].FirstOrDefault();
            var idText = request.Query["id"].FirstOrDefault();
            if (afterText is not null && (!DateTimeOffset.TryParse(afterText, out _) || !Guid.TryParse(idText, out _)))
                return Results.BadRequest(new { error = "Invalid cursor" });
            var after = afterText is null ? DateTimeOffset.MinValue : DateTimeOffset.Parse(afterText);
            var id = afterText is null ? Guid.Empty : Guid.Parse(idText!);
            await using var command = db.CreateCommand("""
                SELECT id,source,event_type,aggregate_id,created_at,payload::text,correlation_id
                FROM outbox_events WHERE event_type=ANY(@types) AND (created_at,id)>(@after,@id)
                ORDER BY created_at,id LIMIT 100
                """);
            command.Parameters.AddWithValue("types", allowed);
            command.Parameters.AddWithValue("after", after.UtcDateTime);
            command.Parameters.AddWithValue("id", id);
            var events = new List<OutboxEnvelope>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                using var payload = JsonDocument.Parse(reader.GetString(5));
                events.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                    reader.GetInt64(3), reader.GetDateTime(4), payload.RootElement.Clone(),
                    reader.IsDBNull(6) ? null : reader.GetGuid(6)));
            }
            return Results.Ok(events);
        });
        app.MapGet("/internal/refs/{source}/{resource}/{id}", async Task<IResult> (HttpRequest request, string source, string resource, long id, NpgsqlDataSource db) =>
        {
            if (!ApiHost.Authorized(request)) return Results.Json(new { error = "Invalid API key" }, statusCode: 401);
            await using var command = db.CreateCommand("SELECT payload::text FROM service_refs WHERE source = @source AND resource = @resource AND id = @id");
            command.Parameters.AddWithValue("source", source);
            command.Parameters.AddWithValue("resource", resource);
            command.Parameters.AddWithValue("id", id);
            var payload = (string?)await command.ExecuteScalarAsync();
            return payload is null ? Results.NotFound(new { error = "Reference not found" }) : Results.Content(payload, "application/json");
        });
        app.MapPost("/internal/events", async Task<IResult> (HttpRequest request, NpgsqlDataSource db) =>
        {
            if (!ApiHost.Authorized(request)) return Results.Json(new { error = "Invalid API key" }, statusCode: 401);
            if (!request.HasJsonContentType()) return Results.BadRequest(new { error = "JSON required" });
            var message = await request.ReadFromJsonAsync<OutboxEnvelope>();
            if (message is null || message.Id == Guid.Empty || string.IsNullOrWhiteSpace(message.Source)
                || string.IsNullOrWhiteSpace(message.Type)
                || (message.AggregateId < 1 && !(message.AggregateId == 0 && destination == "audit" && message.Type == "audit.activity"))
                || message.OccurredAt == default || message.Payload.ValueKind != JsonValueKind.Object)
                return Results.BadRequest(new { error = "Invalid event" });

            await using var connection = await db.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using var insert = new NpgsqlCommand("INSERT INTO inbox_events (id, source, event_type) VALUES (@id, @source, @type) ON CONFLICT (id) DO NOTHING RETURNING id", connection, transaction);
            insert.Parameters.AddWithValue("id", message.Id);
            insert.Parameters.AddWithValue("source", message.Source);
            insert.Parameters.AddWithValue("type", message.Type);
            var inserted = await insert.ExecuteScalarAsync();
            if (inserted is not null)
            {
                using var correlation = CorrelationContext.Begin(message.CorrelationId);
                await ApplyAsync(connection, transaction, destination, message);
                if (app.Services.GetService<IOutboxBusinessHandler>() is { } handler)
                    await handler.ApplyAsync(connection, transaction, message);
            }
            await transaction.CommitAsync();
            return Results.Ok(new { accepted = true });
        });
    }

    private static async Task ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string destination, OutboxEnvelope message)
    {
        if (destination == "user" && message.Source == "auth" && message.Type == "account.email_changed")
        {
            await using var change = new NpgsqlCommand("""
                UPDATE user_profiles SET email = @email
                WHERE id = @id AND role = 'USER' AND (email = @old OR email = @email)
                """, connection, transaction);
            change.Parameters.AddWithValue("id", message.AggregateId);
            change.Parameters.AddWithValue("email", message.Payload.GetProperty("email").GetString()!);
            change.Parameters.AddWithValue("old", message.Payload.GetProperty("old_email").GetString()!);
            await change.ExecuteNonQueryAsync();
            return;
        }
        if (destination == "user" && message.Source == "auth" && message.Type == "account.registered")
        {
            var profile = message.Payload;
            await using var create = new NpgsqlCommand("""
                INSERT INTO user_profiles (id, email, phone, full_name, role)
                VALUES (@id, @email, @phone, @name, @role)
                ON CONFLICT (id) DO NOTHING
                """, connection, transaction);
            create.Parameters.AddWithValue("id", message.AggregateId);
            create.Parameters.AddWithValue("email", profile.GetProperty("email").GetString()!);
            create.Parameters.Add(new NpgsqlParameter("phone", NpgsqlDbType.Varchar) { Value = (object?)profile.GetProperty("phone").GetString() ?? DBNull.Value });
            create.Parameters.AddWithValue("name", profile.GetProperty("full_name").GetString()!);
            create.Parameters.AddWithValue("role", profile.GetProperty("role").GetString()!);
            await create.ExecuteNonQueryAsync();
            await using var read = new NpgsqlCommand("SELECT id, email, phone, full_name, role, created_at FROM user_profiles WHERE id = @id", connection, transaction);
            read.Parameters.AddWithValue("id", message.AggregateId);
            var rows = await ApiHost.ReadRows(read);
            if (rows.Count == 0 || !string.Equals((string?)rows[0]["email"], profile.GetProperty("email").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Auth account conflicts with an existing user profile");
            await EnqueueAsync(connection, transaction, "user", "user_profiles.upserted", message.AggregateId, new { id = message.AggregateId });
            return;
        }
        if (!message.Type.EndsWith(".upserted", StringComparison.Ordinal)) return;
        var resource = message.Type[..^".upserted".Length];
        await using var upsert = new NpgsqlCommand("""
            INSERT INTO service_refs (source, resource, id, payload, event_at) VALUES (@source, @resource, @id, @payload, @event_at)
            ON CONFLICT (source, resource, id) DO UPDATE SET payload = EXCLUDED.payload, event_at = EXCLUDED.event_at, updated_at = now()
            WHERE service_refs.event_at <= EXCLUDED.event_at
            """, connection, transaction);
        upsert.Parameters.AddWithValue("source", message.Source);
        upsert.Parameters.AddWithValue("resource", resource);
        upsert.Parameters.AddWithValue("id", message.AggregateId);
        upsert.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = message.Payload.GetRawText() });
        upsert.Parameters.AddWithValue("event_at", message.OccurredAt);
        await upsert.ExecuteNonQueryAsync();
    }
}

public sealed class OutboxPublisher(NpgsqlDataSource db, OutboxSettings settings, IHttpClientFactory clients, ILogger<OutboxPublisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await PublishBatch(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Outbox delivery failed"); }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task PublishBatch(CancellationToken cancellationToken)
    {
        await using var claim = db.CreateCommand("""
            UPDATE outbox_events SET locked_until = now() + interval '30 seconds'
            WHERE id IN (
                SELECT id FROM outbox_events
                WHERE delivered_at IS NULL AND next_attempt_at <= now() AND event_type <> 'audit.activity'
                  AND (NOT (event_type = ANY(@broker_types)) OR event_type = ANY(@dual_types))
                  AND (locked_until IS NULL OR locked_until < now())
                ORDER BY created_at LIMIT 20 FOR UPDATE SKIP LOCKED
            )
            RETURNING id, source, event_type, aggregate_id, created_at, payload::text, attempts, correlation_id
            """);
        claim.Parameters.AddWithValue("broker_types", settings.BrokerTypes);
        claim.Parameters.AddWithValue("dual_types", settings.DualTypes);
        var batch = new List<(OutboxEnvelope Message, int Attempts)>();
        await using (var reader = await claim.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken))
            {
                using var json = JsonDocument.Parse(reader.GetString(5));
                batch.Add((new OutboxEnvelope(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetFieldValue<DateTime>(4), json.RootElement.Clone(), reader.IsDBNull(7) ? null : reader.GetGuid(7)), reader.GetInt32(6)));
            }

        foreach (var item in batch)
        {
            var success = true;
            foreach (var target in settings.Targets)
            {
                try
                {
                    using var client = clients.CreateClient("outbox");
                    using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = JsonContent.Create(item.Message) };
                    request.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
                    if (item.Message.CorrelationId is { } correlation)
                        request.Headers.Add("x-correlation-id", correlation.ToString("D"));
                    using var response = await client.SendAsync(request, cancellationToken);
                    if (!response.IsSuccessStatusCode)
                    {
                        logger.LogWarning("Outbox target {Target} rejected event {EventId} with HTTP {StatusCode}", target, item.Message.Id, (int)response.StatusCode);
                        success = false;
                        break;
                    }
                }
                catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
                {
                    logger.LogWarning(error, "Outbox target unavailable: {Target}", target);
                    success = false;
                    break;
                }
            }
            await using var update = db.CreateCommand(success
                ? "UPDATE outbox_events SET delivered_at = now(), locked_until = NULL WHERE id = @id"
                : "UPDATE outbox_events SET attempts = attempts + 1, next_attempt_at = now() + @delay, locked_until = NULL WHERE id = @id");
            update.Parameters.AddWithValue("id", item.Message.Id);
            if (!success) update.Parameters.AddWithValue("delay", TimeSpan.FromSeconds(Math.Min(60, 1 << Math.Min(item.Attempts + 1, 6))));
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
