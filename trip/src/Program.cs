using Bus.Api;
using BusBooking.Contracts.Catalog.V1;
using BusBooking.Contracts.Fleet.V1;
using BusBooking.Contracts.Dispatch.V1;
using Grpc.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Npgsql;

var app = ApiHost.Create(args, "trip", enableBearer: true, configureBuilder: builder =>
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(3000, listen => listen.Protocols = HttpProtocols.Http1);
        options.ListenAnyIP(int.Parse(Environment.GetEnvironmentVariable("GRPC_PORT") ?? "50052"),
            listen => listen.Protocols = HttpProtocols.Http2);
    });
    builder.Services.AddGrpc();
    builder.Services.AddSingleton<SeatRedisLock>();
    builder.Services.AddSingleton<TripLocationsCache>();
    BrokerTransport.Add(builder.Services, "trip", consume: false);
    var catalogAddress = Environment.GetEnvironmentVariable("CATALOG_GRPC_URL")
        ?? throw new InvalidOperationException("CATALOG_GRPC_URL is required");
    builder.Services.AddGrpcClient<RouteQuery.RouteQueryClient>(options => options.Address = new Uri(catalogAddress));
    var fleetAddress = Environment.GetEnvironmentVariable("FLEET_GRPC_URL")
        ?? throw new InvalidOperationException("FLEET_GRPC_URL is required");
    builder.Services.AddGrpcClient<VehicleQuery.VehicleQueryClient>(options => options.Address = new Uri(fleetAddress));
    builder.Services.AddGrpcClient<AssignmentQuery.AssignmentQueryClient>(options => options.Address = new Uri(
        Environment.GetEnvironmentVariable("DISPATCH_GRPC_URL") ?? throw new InvalidOperationException("DISPATCH_GRPC_URL is required")));
    builder.Services.AddSingleton<IOutboxBusinessHandler, TripOperationsInbox>();
    var authUrl = Environment.GetEnvironmentVariable("AUTH_SERVICE_URL") ?? throw new InvalidOperationException("AUTH_SERVICE_URL is required");
    builder.Services.AddHttpClient("auth-session", client =>
    {
        client.BaseAddress = new Uri(authUrl);
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddHttpClient("driver-scope", client =>
    {
        client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("DRIVER_SERVICE_URL") ?? throw new InvalidOperationException("DRIVER_SERVICE_URL is required"));
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddHttpClient("employee-scope", client =>
    {
        client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("EMPLOYEE_SERVICE_URL") ?? throw new InvalidOperationException("EMPLOYEE_SERVICE_URL is required"));
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddHostedService<TripSnapshotBackfill>();
    builder.Services.AddHostedService<SeatHoldExpiry>();
});
var legacyTripWrites = Environment.GetEnvironmentVariable("LEGACY_TRIP_WRITES") == "true";
ApiHost.MapResource(app, new ResourceDefinition("trips", ["route_id", "bus_id", "departure_time", "arrival_time", "base_price", "status"], ["route_id", "bus_id", "departure_time", "arrival_time", "base_price"], ReadOnly: !legacyTripWrites, AllowBearerRead: true,
    References: [new ReferenceRule("route_id", "catalog", "routes"), new ReferenceRule("bus_id", "catalog", "buses")], PublishEvent: true));
ApiHost.MapResource(app, new ResourceDefinition("trip_seats", ["trip_id", "seat_code", "price", "status"], ["trip_id", "seat_code", "price"], ReadOnly: !legacyTripWrites, AllowBearerRead: true));
await TripSchema.ApplyAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
await OutboxInfrastructure.InitializeAsync(app);
TripEndpoints.Map(app);
TripCancellation.Map(app);
DriverTripEndpoints.Map(app);
EmployeeTripEndpoints.Map(app);
app.MapGrpcService<SeatReservationGrpcService>();
app.MapGrpcService<TripQueryGrpcService>();
app.MapGet("/internal/grpc/routes/{id}", async Task<IResult> (HttpRequest request, string id,
    RouteQuery.RouteQueryClient client, CancellationToken cancellationToken) =>
{
    if (!ApiHost.Authorized(request)) return Results.Unauthorized();
    var apiKey = Environment.GetEnvironmentVariable("INTERNAL_API_KEY")!;
    try
    {
        var result = await client.GetRouteSnapshotAsync(new GetRouteSnapshotRequest { RouteId = id },
            new Metadata { { "x-api-key", apiKey } }, deadline: DateTime.UtcNow.AddSeconds(3),
            cancellationToken: cancellationToken);
        return Results.Ok(result);
    }
    catch (RpcException error) when (error.StatusCode == StatusCode.NotFound) { return Results.NotFound(); }
    catch (RpcException error) when (error.StatusCode == StatusCode.InvalidArgument) { return Results.BadRequest(); }
    catch (RpcException error) when (error.StatusCode is StatusCode.DeadlineExceeded or StatusCode.Unavailable)
    { return Results.StatusCode(503); }
});
app.Run();

