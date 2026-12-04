using Bus.Api;
using BusBooking.Contracts.Catalog.V1;
using Grpc.Core;

var app = ApiHost.Create(args, "trip", enableBearer: true, configureBuilder: builder =>
{
    var catalogAddress = Environment.GetEnvironmentVariable("CATALOG_GRPC_URL")
        ?? throw new InvalidOperationException("CATALOG_GRPC_URL is required");
    builder.Services.AddGrpcClient<RouteQuery.RouteQueryClient>(options => options.Address = new Uri(catalogAddress));
});
ApiHost.MapResource(app, new ResourceDefinition("trips", ["route_id", "bus_id", "departure_time", "arrival_time", "base_price", "status"], ["route_id", "bus_id", "departure_time", "arrival_time", "base_price"], AllowBearerRead: true,
    References: [new ReferenceRule("route_id", "catalog", "routes"), new ReferenceRule("bus_id", "catalog", "buses")], PublishEvent: true));
ApiHost.MapResource(app, new ResourceDefinition("trip_seats", ["trip_id", "seat_code", "price", "status"], ["trip_id", "seat_code", "price"], AllowBearerRead: true));
await OutboxInfrastructure.InitializeAsync(app);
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

