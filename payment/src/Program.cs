using Bus.Api;
using BusBooking.Contracts.Booking.V1;

using Npgsql;

var app = ApiHost.Create(args, "payment", enableBearer: true, configureBuilder: builder =>
{
    BrokerTransport.Add(builder.Services, "payment", consume: false);
    builder.Services.AddSingleton<StripeTestProvider>();
    builder.Services.AddGrpcClient<BookingQuery.BookingQueryClient>(options => options.Address = new Uri(
        Environment.GetEnvironmentVariable("BOOKING_GRPC_URL")
        ?? throw new InvalidOperationException("BOOKING_GRPC_URL is required")));
    builder.Services.AddHttpClient("auth-session", client =>
    {
        client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("AUTH_SERVICE_URL")
            ?? throw new InvalidOperationException("AUTH_SERVICE_URL is required"));
        client.Timeout = TimeSpan.FromSeconds(3);
    });
});
await PaymentSchema.ApplyAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
await OutboxInfrastructure.InitializeAsync(app);
await using (var backfill = app.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand("""
    INSERT INTO outbox_events(id,source,event_type,aggregate_id,payload)
    SELECT gen_random_uuid(),'payment',
           CASE WHEN p.status='REFUNDED' THEN 'payment.refunded' ELSE 'payment.succeeded' END,
           p.id,jsonb_build_object('id',p.id,'booking_id',p.booking_id,'actor_id',p.actor_id,
               'amount',p.amount,'currency',p.currency,'status',p.status,
               'transaction_ref',p.transaction_ref,'paid_at',p.paid_at)
    FROM payments p WHERE p.status IN ('SUCCEEDED','REFUNDED')
      AND NOT EXISTS (SELECT 1 FROM outbox_events o WHERE o.source='payment'
        AND o.aggregate_id=p.id AND o.event_type=CASE WHEN p.status='REFUNDED'
            THEN 'payment.refunded' ELSE 'payment.succeeded' END)
    """)) await backfill.ExecuteNonQueryAsync();
PaymentEndpoints.Map(app);
app.MapGet("/internal/reporting/reconciliation", async Task<IResult> (HttpRequest request, NpgsqlDataSource db) =>
{
    if (!ApiHost.Authorized(request)) return Results.Unauthorized();
    if (!DateTimeOffset.TryParse(request.Query["from"], out var from) ||
        !DateTimeOffset.TryParse(request.Query["to"], out var to) || from >= to ||
        to - from > TimeSpan.FromDays(366)) return Results.BadRequest();
    var currency = request.Query["currency"].FirstOrDefault() ?? "VND";
    await using var command = db.CreateCommand("""
        SELECT coalesce(sum(p.amount) FILTER (WHERE p.status IN ('SUCCEEDED','REFUNDED')),0),
               coalesce(sum(coalesce(r.amount,0)),0),
               count(*) FILTER (WHERE p.status IN ('SUCCEEDED','REFUNDED'))
        FROM payments p LEFT JOIN LATERAL (
            SELECT sum(amount) AS amount FROM refunds WHERE payment_id=p.id AND status='SUCCEEDED'
        ) r ON true
        WHERE p.paid_at>=@from AND p.paid_at<@to AND p.currency=@currency
        """);
    command.Parameters.AddWithValue("from", from.UtcDateTime);
    command.Parameters.AddWithValue("to", to.UtcDateTime);
    command.Parameters.AddWithValue("currency", currency);
    await using var reader = await command.ExecuteReaderAsync();
    await reader.ReadAsync();
    return Results.Ok(new { currency, from, to, gross_amount = reader.GetDecimal(0),
        refunded_amount = reader.GetDecimal(1), net_amount = reader.GetDecimal(0) - reader.GetDecimal(1),
        payment_count = reader.GetInt64(2) });
});
app.Run();

