using Bus.Api;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

var bookingId = long.Parse(Required("BOOKING_ID"));
var db = NpgsqlDataSource.Create(Required("BOOKING_DATABASE_URL"));
await using var command = db.CreateCommand("""
    SELECT payload::text FROM outbox_events WHERE source='booking' AND event_type='booking.confirmed'
      AND aggregate_id=@booking ORDER BY created_at DESC LIMIT 1
    """);
command.Parameters.AddWithValue("booking", bookingId);
var payload = (string?)await command.ExecuteScalarAsync()
    ?? throw new InvalidOperationException("Confirmed booking event missing");

var services = new ServiceCollection();
services.AddLogging();
services.AddMassTransit(config => config.UsingRabbitMq((_, bus) =>
{
    bus.Host(Required("RABBITMQ_HOST"), "/", host =>
    {
        host.Username(Required("RABBITMQ_USER"));
        host.Password(Required("RABBITMQ_PASSWORD"));
    });
}));
await using var provider = services.BuildServiceProvider();
var bus = provider.GetRequiredService<IBusControl>();
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
await bus.StartAsync(timeout.Token);
for (var index = 0; index < 5; index++)
    await bus.Publish(new BrokerIntegrationEvent(Guid.NewGuid(), "booking", "booking.confirmed",
        bookingId, DateTimeOffset.UtcNow, payload), timeout.Token);
await bus.StopAsync(timeout.Token);
await db.DisposeAsync();
Console.WriteLine($"Published five confirmed-booking replays for booking {bookingId} through RabbitMQ.");

static string Required(string name) => Environment.GetEnvironmentVariable(name)
    ?? throw new InvalidOperationException($"{name} is required");
