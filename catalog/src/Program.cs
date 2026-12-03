using Bus.Api;

var app = ApiHost.Create(args, "catalog", enableBearer: true);
ApiHost.MapResource(app, new ResourceDefinition("operators", ["name", "phone", "status"], ["name"], AllowBearerRead: true));
ApiHost.MapResource(app, new ResourceDefinition("stations", ["name", "city", "address"], ["name", "city", "address"], AllowBearerRead: true));
ApiHost.MapResource(app, new ResourceDefinition("routes", ["origin_station_id", "destination_station_id", "distance_km", "duration_min"], ["origin_station_id", "destination_station_id", "distance_km", "duration_min"], AllowBearerRead: true, PublishEvent: true));
ApiHost.MapResource(app, new ResourceDefinition("buses", ["operator_id", "plate_number", "bus_type", "total_seats"], ["operator_id", "plate_number", "bus_type", "total_seats"], AllowBearerRead: true, PublishEvent: true));
ApiHost.MapResource(app, new ResourceDefinition("seat_templates", ["bus_id", "seat_code", "floor", "row_no", "col_no"], ["bus_id", "seat_code", "floor", "row_no", "col_no"], AllowBearerRead: true));
await OutboxInfrastructure.InitializeAsync(app);
app.Run();

