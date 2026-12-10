using Bus.Api;
using BusBooking.Contracts.Trip.V1;
using BusBooking.Contracts.Dispatch.V1;
using Microsoft.AspNetCore.SignalR;
using Npgsql;

var app = ApiHost.Create(args, "tracking", enableBearer: true, configureBuilder: builder =>
{
    builder.Services.AddSignalR();
    BrokerTransport.Add(builder.Services, "tracking", consume: true);
    builder.Services.AddSingleton<TrackingAccess>();
    builder.Services.AddHttpClient<TrackingRouteProvider>(client => client.Timeout = TimeSpan.FromSeconds(4));
    builder.Services.AddGrpcClient<TripQuery.TripQueryClient>(o => o.Address = new Uri(Environment.GetEnvironmentVariable("TRIP_GRPC_URL")!));
    builder.Services.AddGrpcClient<AssignmentQuery.AssignmentQueryClient>(o => o.Address = new Uri(Environment.GetEnvironmentVariable("DISPATCH_GRPC_URL")!));
    foreach (var (name, variable) in new[] { ("auth-session", "AUTH_SERVICE_URL"), ("ticket-access", "TICKET_SERVICE_URL"),
        ("driver-scope", "DRIVER_SERVICE_URL"), ("employee-scope", "EMPLOYEE_SERVICE_URL") })
        builder.Services.AddHttpClient(name, c => { c.BaseAddress = new Uri(Environment.GetEnvironmentVariable(variable)!); c.Timeout = TimeSpan.FromSeconds(3); });
    builder.Services.AddSingleton<IOutboxBusinessHandler, TrackingInbox>();
    builder.Services.AddHostedService<SimulationWorker>();
});
await TrackingSchema.ApplyAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
await OutboxInfrastructure.InitializeAsync(app);
app.MapHub<TrackingHub>("/hubs/tracking").RequireAuthorization();
TrackingEndpoints.Map(app);
app.Run();
