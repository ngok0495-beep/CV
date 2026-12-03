using Bus.Api;

var app = ApiHost.Create(args, "payment");
ApiHost.MapResource(app, new ResourceDefinition("payments", ["booking_id", "amount", "method", "status", "transaction_ref", "paid_at"], ["booking_id", "amount", "method"],
    References: [new ReferenceRule("booking_id", "booking", "bookings")], PublishEvent: true));
ApiHost.MapResource(app, new ResourceDefinition("refunds", ["payment_id", "amount", "reason", "status"], ["payment_id", "amount", "reason"]));
await OutboxInfrastructure.InitializeAsync(app);
app.Run();

