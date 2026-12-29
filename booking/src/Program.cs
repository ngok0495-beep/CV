using Bus.Api;
using BusBooking.Contracts.Trip.V1;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Npgsql;

var app = ApiHost.Create(args, "booking", enableBearer: true, configureBuilder: builder =>
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(3000, listen => listen.Protocols = HttpProtocols.Http1);
        options.ListenAnyIP(int.Parse(Environment.GetEnvironmentVariable("GRPC_PORT") ?? "50053"),
            listen => listen.Protocols = HttpProtocols.Http2);
    });
    builder.Services.AddGrpc();
    BrokerTransport.Add(builder.Services, "booking", consume: true);
    var tripAddress = Environment.GetEnvironmentVariable("TRIP_GRPC_URL")
        ?? throw new InvalidOperationException("TRIP_GRPC_URL is required");
    builder.Services.AddGrpcClient<SeatReservation.SeatReservationClient>(options => options.Address = new Uri(tripAddress));
    builder.Services.AddGrpcClient<TripQuery.TripQueryClient>(options => options.Address = new Uri(tripAddress));
    var authUrl = Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")
        ?? throw new InvalidOperationException("AUTH_SERVICE_URL is required");
    builder.Services.AddHttpClient("auth-session", client =>
    {
        client.BaseAddress = new Uri(authUrl);
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddHttpClient("payment", client =>
    {
        client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("PAYMENT_SERVICE_URL")
            ?? throw new InvalidOperationException("PAYMENT_SERVICE_URL is required"));
        client.Timeout = TimeSpan.FromSeconds(5);
    });
    builder.Services.AddHttpClient("employee-scope", client =>
    {
        client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("EMPLOYEE_SERVICE_URL") ?? throw new InvalidOperationException("EMPLOYEE_SERVICE_URL is required"));
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddHttpClient("user-lookup", client =>
    {
        client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("USER_SERVICE_URL") ?? throw new InvalidOperationException("USER_SERVICE_URL is required"));
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddHttpClient("ticket-status", client =>
    {
        client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("TICKET_SERVICE_URL") ?? throw new InvalidOperationException("TICKET_SERVICE_URL is required"));
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddHostedService<BookingHoldReconciler>();
    builder.Services.AddSingleton<IOutboxBusinessHandler, BookingPaymentInbox>();
    builder.Services.AddHostedService<BookingPaymentReconciler>();
    builder.Services.AddHostedService<BookingRefundWorker>();
});
var legacyWrites = Environment.GetEnvironmentVariable("LEGACY_BOOKING_WRITES") == "true";
ApiHost.MapResource(app, new ResourceDefinition("bookings", ["user_id", "trip_id", "total_amount", "status", "hold_expires_at"],
    ["user_id", "trip_id", "total_amount", "hold_expires_at"], ReadOnly: !legacyWrites,
    References: [new ReferenceRule("user_id", "user", "user_profiles"), new ReferenceRule("trip_id", "trip", "trips")], PublishEvent: true));
ApiHost.MapResource(app, new ResourceDefinition("booking_items", ["booking_id", "seat_code", "price", "passenger_name", "passenger_phone"],
    ["booking_id", "seat_code", "price", "passenger_name", "passenger_phone"], ReadOnly: !legacyWrites));
await BookingSchema.ApplyAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
await OutboxInfrastructure.InitializeAsync(app);
await BookingTicketBackfill.EnqueueAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
if (!legacyWrites) BookingCommands.Map(app);
if (!legacyWrites) BookingCancellation.Map(app);
if (!legacyWrites) BookingCancelReview.Map(app);
app.MapGrpcService<BookingQueryGrpcService>();
app.Run();

