using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Messaging.Compatibility.Tests;

public sealed class MessagingCompatibilityTests
{
    [Fact]
    public async Task MassTransitV8ConnectsToRabbitMqAndEfCore10ConnectsToPostgres()
    {
        var connectionString = Required("PHASE0_POSTGRES_URL");
        var rabbitUser = Required("RABBITMQ_USER");
        var rabbitPassword = Required("RABBITMQ_PASSWORD");
        var received = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queueName = $"phase0-compat-{Guid.NewGuid():N}";

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ProbeDbContext>(options => options.UseNpgsql(connectionString));
        services.AddMassTransit(config =>
        {
            // Compile and resolve the agreed PostgreSQL bus/consumer outbox integration.
            // No business publisher or delivery worker is started in this probe.
            config.AddEntityFrameworkOutbox<ProbeDbContext>(options =>
            {
                options.UsePostgres();
                options.UseBusOutbox();
            });
            config.UsingRabbitMq((_, bus) =>
            {
                bus.Host("rabbitmq", "/", host =>
                {
                    host.Username(rabbitUser);
                    host.Password(rabbitPassword);
                });
                bus.ReceiveEndpoint(queueName, endpoint =>
                {
                    endpoint.Durable = false;
                    endpoint.AutoDelete = true;
                    endpoint.Handler<ProbeMessage>(context =>
                    {
                        received.TrySetResult(context.Message.Id);
                        return Task.CompletedTask;
                    });
                });
            });
        });

        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProbeDbContext>();
            Assert.True(await db.Database.CanConnectAsync());
        }

        var bus = provider.GetRequiredService<IBusControl>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await bus.StartAsync(timeout.Token);
        var id = Guid.NewGuid();
        await bus.Publish(new ProbeMessage(id), timeout.Token);
        Assert.Equal(id, await received.Task.WaitAsync(timeout.Token));
        await bus.StopAsync(timeout.Token);
    }

    private static string Required(string name) => Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"{name} is required for this container integration test");

    private sealed class ProbeDbContext(DbContextOptions<ProbeDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddInboxStateEntity();
            modelBuilder.AddOutboxMessageEntity();
            modelBuilder.AddOutboxStateEntity();
        }
    }
}

public sealed record ProbeMessage(Guid Id);
