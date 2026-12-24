using Bus.Api;
using BusBooking.Contracts.Catalog.V1;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Npgsql;

var app = ApiHost.Create(args, "fleet", enableBearer: true, configureBuilder: builder =>
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(3000, listen => listen.Protocols = HttpProtocols.Http1);
        options.ListenAnyIP(int.Parse(Environment.GetEnvironmentVariable("GRPC_PORT") ?? "50054"),
            listen => listen.Protocols = HttpProtocols.Http2);
    });
    builder.Services.AddGrpc();
    var catalogAddress = Environment.GetEnvironmentVariable("CATALOG_GRPC_URL")
        ?? throw new InvalidOperationException("CATALOG_GRPC_URL is required");
    builder.Services.AddGrpcClient<RouteQuery.RouteQueryClient>(options => options.Address = new Uri(catalogAddress));
    builder.Services.AddHttpClient("catalog-migration", client =>
    {
        client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("CATALOG_SERVICE_URL")
            ?? throw new InvalidOperationException("CATALOG_SERVICE_URL is required"));
        client.Timeout = TimeSpan.FromSeconds(10);
    });
    builder.Services.AddHttpClient("auth-session", client =>
    {
        client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")
            ?? throw new InvalidOperationException("AUTH_SERVICE_URL is required"));
        client.Timeout = TimeSpan.FromSeconds(3);
    });
});
var db = app.Services.GetRequiredService<NpgsqlDataSource>();
await FleetSchema.ApplyAsync(db);
await FleetBackfill.RunAsync(db, app.Services.GetRequiredService<IHttpClientFactory>());
await OutboxInfrastructure.InitializeAsync(app);
FleetEndpoints.Map(app);
app.MapGrpcService<VehicleQueryGrpcService>();
app.Run();
