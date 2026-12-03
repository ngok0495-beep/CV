using Bus.Api;

var app = ApiHost.Create(args, "trip", enableBearer: true);
ApiHost.MapResource(app, new ResourceDefinition("trips", ["route_id", "bus_id", "departure_time", "arrival_time", "base_price", "status"], ["route_id", "bus_id", "departure_time", "arrival_time", "base_price"], AllowBearerRead: true,
    References: [new ReferenceRule("route_id", "catalog", "routes"), new ReferenceRule("bus_id", "catalog", "buses")], PublishEvent: true));
ApiHost.MapResource(app, new ResourceDefinition("trip_seats", ["trip_id", "seat_code", "price", "status"], ["trip_id", "seat_code", "price"], AllowBearerRead: true));
await OutboxInfrastructure.InitializeAsync(app);
app.Run();

