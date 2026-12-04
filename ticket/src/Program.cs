using Bus.Api;
using Npgsql;

var app = ApiHost.Create(args, "ticket", enableBearer: true, configureBuilder: builder =>
{
    BrokerTransport.Add(builder.Services, "ticket", consume: true);
    var authUrl = Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")
        ?? throw new InvalidOperationException("AUTH_SERVICE_URL is required");
    builder.Services.AddHttpClient("auth-session", client =>
    {
        client.BaseAddress = new Uri(authUrl);
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddSingleton<IOutboxBusinessHandler, TicketBookingInbox>();
});
await TicketSchema.ApplyAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
await OutboxInfrastructure.InitializeAsync(app);
TicketEndpoints.Map(app);
app.Run();
