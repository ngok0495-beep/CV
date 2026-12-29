using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Bus.Api;

public sealed record BrokerIntegrationEvent(Guid Id, string Source, string Type, long AggregateId,
    DateTimeOffset OccurredAt, string Payload, Guid? CorrelationId = null);

public static class BrokerTransport
{
    public static void Add(IServiceCollection services, string source, bool consume)
    {
        var host = Required("RABBITMQ_HOST");
        var user = Required("RABBITMQ_USER");
        var password = Required("RABBITMQ_PASSWORD");
        services.AddMassTransit(config =>
        {
            if (consume) config.AddConsumer<BrokerInboxConsumer>();
            config.UsingRabbitMq((context, bus) =>
            {
                bus.Host(host, "/", options =>
                {
                    options.Username(user);
                    options.Password(password);
                });
                if (consume)
                    bus.ReceiveEndpoint($"{source}-integration-v1", endpoint =>
                    {
                        endpoint.UseMessageRetry(retry => retry.Interval(5, TimeSpan.FromSeconds(2)));
                        endpoint.ConfigureConsumer<BrokerInboxConsumer>(context);
                    });
            });
        });
    }

    private static string Required(string name) => Environment.GetEnvironmentVariable(name)
        is { Length: > 0 } value ? value : throw new InvalidOperationException($"{name} is required");
}

public sealed class BrokerInboxConsumer(NpgsqlDataSource db, IOutboxBusinessHandler handler,
    OutboxSettings settings) : IConsumer<BrokerIntegrationEvent>
{
    public async Task Consume(ConsumeContext<BrokerIntegrationEvent> context)
    {
        try { await ConsumeCore(context); }
        catch
        {
            MessagingDiagnostics.FailedAttempt();
            throw;
        }
    }

    private async Task ConsumeCore(ConsumeContext<BrokerIntegrationEvent> context)
    {
        var message = context.Message;
        var interested = settings.Source switch
        {
            "booking" => (message.Source == "payment" && message.Type.StartsWith("payment.", StringComparison.Ordinal))
                || (message.Source == "trip" && message.Type == "trip.cancelled"),
            "ticket" => message.Source == "booking" && message.Type is "booking.confirmed" or "booking.refunded",
            "notification" => message.Source == "ticket" && message.Type == "ticket.issued",
            "tracking" => message.Source == "trip" && message.Type is "trip.departed" or "trip.completed" or "trip.cancelled",
            "reporting" => (message.Source == "payment" && message.Type is "payment.succeeded" or "payment.refunded")
                || (message.Source == "booking" && message.Type == "bookings.upserted")
                || (message.Source == "ticket" && message.Type is "ticket.issued" or "ticket.checked_in")
                || (message.Source == "employee" && message.Type is "shift.clocked_in" or "shift.clocked_out"),
            _ => false
        };
        if (!interested) return;
        using var payload = JsonDocument.Parse(message.Payload);
        if (message.Id == Guid.Empty || message.AggregateId < 1 || payload.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Invalid integration event");
        await using var connection = await db.OpenConnectionAsync(context.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(context.CancellationToken);
        await using var insert = new NpgsqlCommand("""
            INSERT INTO inbox_events(id,source,event_type) VALUES (@id,@source,@type)
            ON CONFLICT (id) DO NOTHING RETURNING id
            """, connection, transaction);
        insert.Parameters.AddWithValue("id", message.Id);
        insert.Parameters.AddWithValue("source", message.Source);
        insert.Parameters.AddWithValue("type", message.Type);
        var inserted = await insert.ExecuteScalarAsync(context.CancellationToken) is not null;
        if (inserted)
        {
            using var correlation = CorrelationContext.Begin(message.CorrelationId);
            await handler.ApplyAsync(connection, transaction,
                new OutboxEnvelope(message.Id, message.Source, message.Type, message.AggregateId,
                    message.OccurredAt, payload.RootElement.Clone(), message.CorrelationId));
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AUDIT_SERVICE_URL")))
                await OutboxInfrastructure.EnqueueAsync(connection, transaction, settings.Source, "audit.activity", 0,
                    new { actor_id = 0, actor_role = "SYSTEM", action = "CONSUME",
                        resource = message.Type.Length <= 180 && !message.Type.Contains('?') ? "/broker/" + message.Type : "/broker/event",
                        target_id = message.AggregateId, status_code = 200,
                        correlation_id = message.CorrelationId is { } id && id != Guid.Empty ? id : message.Id });
        }
        await transaction.CommitAsync(context.CancellationToken);
        MessagingDiagnostics.Processed(!inserted);
    }
}

public sealed class BrokerOutboxPublisher(NpgsqlDataSource db, OutboxSettings settings, IPublishEndpoint publisher,
    ILogger<BrokerOutboxPublisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await PublishBatch(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Broker outbox delivery failed"); }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task PublishBatch(CancellationToken token)
    {
        await using var claim = db.CreateCommand("""
            UPDATE outbox_events SET locked_until=now()+interval '30 seconds'
            WHERE id IN (
                SELECT id FROM outbox_events WHERE next_attempt_at<=now()
                  AND event_type=ANY(@types) AND (locked_until IS NULL OR locked_until<now())
                  AND ((event_type=ANY(@dual_types) AND broker_delivered_at IS NULL)
                    OR (event_type<>ALL(@dual_types) AND delivered_at IS NULL))
                ORDER BY created_at LIMIT 20 FOR UPDATE SKIP LOCKED
            ) RETURNING id,source,event_type,aggregate_id,created_at,payload::text,attempts,correlation_id
            """);
        claim.Parameters.AddWithValue("types", settings.BrokerTypes);
        claim.Parameters.AddWithValue("dual_types", settings.DualTypes);
        var batch = new List<(BrokerIntegrationEvent Message, int Attempts)>();
        await using (var reader = await claim.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
                batch.Add((new BrokerIntegrationEvent(reader.GetGuid(0), reader.GetString(1),
                    reader.GetString(2), reader.GetInt64(3), reader.GetDateTime(4), reader.GetString(5),
                    reader.IsDBNull(7) ? null : reader.GetGuid(7)), reader.GetInt32(6)));
        foreach (var item in batch)
        {
            var success = false;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                await publisher.Publish(item.Message, timeout.Token);
                success = true;
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(error, "Broker unavailable for event {EventId}", item.Message.Id);
            }
            await using var update = db.CreateCommand(success
                ? "UPDATE outbox_events SET broker_delivered_at=now(),delivered_at=CASE WHEN event_type=ANY(@dual_types) THEN delivered_at ELSE now() END,locked_until=NULL WHERE id=@id"
                : "UPDATE outbox_events SET attempts=attempts+1,next_attempt_at=now()+@delay,locked_until=NULL WHERE id=@id");
            update.Parameters.AddWithValue("id", item.Message.Id);
            if (success) update.Parameters.AddWithValue("dual_types", settings.DualTypes);
            if (!success) update.Parameters.AddWithValue("delay", TimeSpan.FromSeconds(Math.Min(60, 1 << Math.Min(item.Attempts + 1, 6))));
            await update.ExecuteNonQueryAsync(token);
        }
    }
}
