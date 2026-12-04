using Bus.Api;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var app = ApiHost.Create(args, "catalog", enableBearer: true, configureBuilder: builder =>
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(3000, listen => listen.Protocols = HttpProtocols.Http1);
        options.ListenAnyIP(int.Parse(Environment.GetEnvironmentVariable("GRPC_PORT") ?? "50051"),
            listen => listen.Protocols = HttpProtocols.Http2);
    });
    builder.Services.AddGrpc();
});
ApiHost.MapResource(app, new ResourceDefinition("operators", ["name", "phone", "status"], ["name"], AllowBearerRead: true));
ApiHost.MapResource(app, new ResourceDefinition("stations", ["name", "city", "address"], ["name", "city", "address"], AllowBearerRead: true));
ApiHost.MapResource(app, new ResourceDefinition("routes", ["origin_station_id", "destination_station_id", "distance_km", "duration_min"], ["origin_station_id", "destination_station_id", "distance_km", "duration_min"], AllowBearerRead: true, PublishEvent: true));
ApiHost.MapResource(app, new ResourceDefinition("buses", ["operator_id", "plate_number", "bus_type", "total_seats"], ["operator_id", "plate_number", "bus_type", "total_seats"], AllowBearerRead: true, PublishEvent: true));
ApiHost.MapResource(app, new ResourceDefinition("seat_templates", ["bus_id", "seat_code", "floor", "row_no", "col_no"], ["bus_id", "seat_code", "floor", "row_no", "col_no"], AllowBearerRead: true));
await OutboxInfrastructure.InitializeAsync(app);
app.MapGrpcService<RouteQueryGrpcService>();
app.Run();

