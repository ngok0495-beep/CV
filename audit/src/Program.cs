using Bus.Api;
using Npgsql;

var app = ApiHost.Create(args, "audit", enableBearer: true, configureBuilder: builder =>
{
    builder.Services.AddSingleton<IOutboxBusinessHandler, AuditInbox>();
    builder.Services.AddHttpClient("auth-session", c =>
    {
        c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")!);
        c.Timeout = TimeSpan.FromSeconds(3);
    });
});
var db = app.Services.GetRequiredService<NpgsqlDataSource>();
await using (var schema = db.CreateCommand(await File.ReadAllTextAsync(
    Path.Combine(AppContext.BaseDirectory, "db", "audit.schema.sql"))))
    await schema.ExecuteNonQueryAsync();
await OutboxInfrastructure.InitializeAsync(app);
AuditEndpoints.Map(app);
app.Run();
