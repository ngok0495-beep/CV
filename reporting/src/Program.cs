using Bus.Api;
using Npgsql;

var app = ApiHost.Create(args, "reporting", enableBearer: true, configureBuilder: builder =>
{
    BrokerTransport.Add(builder.Services, "reporting", consume: true);
    builder.Services.AddStackExchangeRedisCache(options =>
    {
        options.Configuration = Environment.GetEnvironmentVariable("REDIS_URL") ?? "redis:6379,abortConnect=false,connectTimeout=300,syncTimeout=300,connectRetry=0";
        options.InstanceName = "reporting:";
    });
    builder.Services.AddSingleton<ReportingTripCache>();
    builder.Services.AddSingleton<ReportingInbox>();
    builder.Services.AddSingleton<IOutboxBusinessHandler>(sp => sp.GetRequiredService<ReportingInbox>());
    builder.Services.AddHttpClient("auth-session", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
    builder.Services.AddHttpClient("employee-scope", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("EMPLOYEE_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
    builder.Services.AddHttpClient("driver-scope", c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("DRIVER_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(3); });
    foreach (var source in new[] { "booking", "payment", "ticket", "employee", "dispatch" })
        builder.Services.AddHttpClient(source, c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable($"{source.ToUpperInvariant()}_SERVICE_URL")!); c.Timeout = TimeSpan.FromSeconds(8); });
    builder.Services.AddHostedService<ReportingReplayWorker>();
});
await ReportingSchema.ApplyAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
await OutboxInfrastructure.InitializeAsync(app);
ReportingEndpoints.Map(app);
app.Run();
