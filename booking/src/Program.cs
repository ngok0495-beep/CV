using Bus.Api;

var app = ApiHost.Create(args, "booking");
ApiHost.MapResource(app, new ResourceDefinition("bookings", ["user_id", "trip_id", "total_amount", "status", "hold_expires_at"], ["user_id", "trip_id", "total_amount", "hold_expires_at"],
    References: [new ReferenceRule("user_id", "user", "user_profiles"), new ReferenceRule("trip_id", "trip", "trips")], PublishEvent: true));
ApiHost.MapResource(app, new ResourceDefinition("booking_items", ["booking_id", "seat_code", "price", "passenger_name", "passenger_phone"], ["booking_id", "seat_code", "price", "passenger_name", "passenger_phone"]));
await OutboxInfrastructure.InitializeAsync(app);
app.Run();

