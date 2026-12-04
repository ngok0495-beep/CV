using Bus.Api;

using Npgsql;

var app = ApiHost.Create(args, "payment", enableBearer: true, configureBuilder: builder =>
{
    BrokerTransport.Add(builder.Services, "payment", consume: false);
    builder.Services.AddHttpClient("auth-session", client =>
    {
        client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")
            ?? throw new InvalidOperationException("AUTH_SERVICE_URL is required"));
        client.Timeout = TimeSpan.FromSeconds(3);
    });
});
await PaymentSchema.ApplyAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
await OutboxInfrastructure.InitializeAsync(app);
PaymentEndpoints.Map(app);
app.Run();

