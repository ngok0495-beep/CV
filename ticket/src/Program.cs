using Bus.Api;
using BusBooking.Contracts.Booking.V1;
using BusBooking.Contracts.Dispatch.V1;
using BusBooking.Contracts.Trip.V1;
using Npgsql;

var app = ApiHost.Create(args, "ticket", enableBearer: true, configureBuilder: builder =>
{
    BrokerTransport.Add(builder.Services, "ticket", consume: true);
    builder.Services.AddGrpcClient<BookingQuery.BookingQueryClient>(options => options.Address = new Uri(
        Environment.GetEnvironmentVariable("BOOKING_GRPC_URL")
        ?? throw new InvalidOperationException("BOOKING_GRPC_URL is required")));
    builder.Services.AddGrpcClient<AssignmentQuery.AssignmentQueryClient>(options => options.Address = new Uri(
        Environment.GetEnvironmentVariable("DISPATCH_GRPC_URL") ?? throw new InvalidOperationException("DISPATCH_GRPC_URL is required")));
    builder.Services.AddGrpcClient<TripQuery.TripQueryClient>(options => options.Address = new Uri(
        Environment.GetEnvironmentVariable("TRIP_GRPC_URL") ?? throw new InvalidOperationException("TRIP_GRPC_URL is required")));
    builder.Services.AddHostedService<TicketSnapshotVerifier>();
    var authUrl = Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")
        ?? throw new InvalidOperationException("AUTH_SERVICE_URL is required");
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
    builder.Services.AddSingleton<IOutboxBusinessHandler, TicketBookingInbox>();
});
await TicketSchema.ApplyAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
await OutboxInfrastructure.InitializeAsync(app);
TicketEndpoints.Map(app);
TicketBoardingEndpoints.Map(app);
TicketCheckinEndpoints.Map(app);
app.MapGet("/internal/trips/{tripId:long}/users/{userId:long}/access", async Task<IResult> (long tripId, long userId, HttpRequest request, NpgsqlDataSource db) =>
{
    if (!ApiHost.Authorized(request)) return Results.Unauthorized();
    await using var command = db.CreateCommand("SELECT EXISTS(SELECT 1 FROM tickets WHERE trip_id=@trip AND user_id=@user AND status IN ('ISSUED','CHECKED_IN') AND booking_verified_at IS NOT NULL)");
    command.Parameters.AddWithValue("trip", tripId); command.Parameters.AddWithValue("user", userId);
    return Results.Ok(new { allowed = (bool)(await command.ExecuteScalarAsync())! });
});
app.Run();
