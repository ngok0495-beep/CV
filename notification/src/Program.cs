using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bus.Api;
using MailKit;
using MailKit.Security;
using MimeKit;
using Npgsql;

var app = ApiHost.Create(args, "notification", configureBuilder: builder =>
{
    BrokerTransport.Add(builder.Services, "notification", consume: true);
    builder.Services.AddSingleton<IOutboxBusinessHandler, NotificationTicketInbox>();
    builder.Services.AddHostedService<NotificationDeliveryWorker>();
    builder.Services.AddHttpClient("user-profile", client =>
    {
        client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("USER_SERVICE_URL")
            ?? throw new InvalidOperationException("USER_SERVICE_URL is required"));
        client.Timeout = TimeSpan.FromSeconds(4);
    });
});
await NotificationTicketSchema.ApplyAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
ApiHost.MapResource(app, new ResourceDefinition("notifications", ["channel", "recipient", "subject", "body"], ["channel", "recipient", "body"], ReadOnly: true));

app.MapPost("/notifications", SendNotification);
app.MapPost("/send", SendNotification);
await OutboxInfrastructure.InitializeAsync(app);
app.Run();

async Task<IResult> SendNotification(HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients)
{
    if (!ApiHost.Authorized(request)) return Results.Json(new { error = "Invalid API key" }, statusCode: 401);
    if (!request.HasJsonContentType()) return Results.BadRequest(new { error = "Content-Type must be application/json" });
    var input = await request.ReadFromJsonAsync<Notification.Models.SendRequest>();
    if (input is null || input.Channel is not ("EMAIL" or "SMS") || string.IsNullOrWhiteSpace(input.Recipient) || string.IsNullOrWhiteSpace(input.Body) || (input.Channel == "EMAIL" && string.IsNullOrWhiteSpace(input.Subject)))
        return Results.BadRequest(new { error = "channel, recipient, body, and subject for EMAIL are required" });
    if (input.Channel == "EMAIL" && (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SMTP_HOST")) || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SMTP_FROM"))))
        return Results.Json(new { error = "SMTP is not configured" }, statusCode: 503);
    if (input.Channel == "SMS" && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SMS_GATEWAY_URL")))
        return Results.Json(new { error = "SMS gateway is not configured" }, statusCode: 503);

    await using var insert = db.CreateCommand("INSERT INTO notifications (channel, recipient, subject, body) VALUES (@channel, @recipient, @subject, @body) RETURNING *");
    insert.Parameters.AddWithValue("channel", input.Channel);
    insert.Parameters.AddWithValue("recipient", input.Recipient.Trim());
    insert.Parameters.AddWithValue("subject", (object?)input.Subject ?? DBNull.Value);
    insert.Parameters.AddWithValue("body", input.Body);
    var created = (await ApiHost.ReadRows(insert))[0];
    var id = Convert.ToInt64(created["id"]);
    try
    {
        if (input.Channel == "EMAIL")
        {
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse(Environment.GetEnvironmentVariable("SMTP_FROM")!));
            message.To.Add(MailboxAddress.Parse(input.Recipient));
            message.Subject = input.Subject!;
            message.Body = new TextPart("plain") { Text = input.Body };
            using var smtp = new MailKit.Net.Smtp.SmtpClient();
            var port = int.TryParse(Environment.GetEnvironmentVariable("SMTP_PORT"), out var configuredPort) ? configuredPort : 587;
            await smtp.ConnectAsync(Environment.GetEnvironmentVariable("SMTP_HOST")!, port, SecureSocketOptions.Auto);
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMTP_USER")))
                await smtp.AuthenticateAsync(Environment.GetEnvironmentVariable("SMTP_USER")!, Environment.GetEnvironmentVariable("SMTP_PASSWORD") ?? string.Empty);
            await smtp.SendAsync(message);
            try { await smtp.DisconnectAsync(true); }
            catch (Exception error) { app.Logger.LogWarning(error, "SMTP disconnect failed after message delivery"); }
        }
        else
        {
            using var client = clients.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(10);
            var token = Environment.GetEnvironmentVariable("SMS_GATEWAY_TOKEN");
            if (!string.IsNullOrEmpty(token)) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.PostAsJsonAsync(Environment.GetEnvironmentVariable("SMS_GATEWAY_URL"), new { to = input.Recipient, message = input.Body });
            response.EnsureSuccessStatusCode();
        }
    }
    catch (Exception error)
    {
        await using var failed = db.CreateCommand("UPDATE notifications SET status = 'FAILED', error_message = @error WHERE id = @id");
        failed.Parameters.AddWithValue("id", id);
        failed.Parameters.AddWithValue("error", error.Message[..Math.Min(error.Message.Length, 1000)]);
        await failed.ExecuteNonQueryAsync();
        return Results.Json(new { error = "Delivery failed", notification_id = id }, statusCode: 502);
    }
    await using var update = db.CreateCommand("UPDATE notifications SET status = 'SENT', sent_at = now() WHERE id = @id RETURNING *");
    update.Parameters.AddWithValue("id", id);
    return Results.Created($"/notifications/{id}", (await ApiHost.ReadRows(update))[0]);
}
